using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ApiBioStarPura;

// ============================ Fabrica de HttpClient ============================

/// <summary>
/// Construye el HttpClient hacia BioStar con su URL, timeout y reglas TLS.
/// BioStar usa certificado autofirmado: se acepta solo para el host
/// configurado y, si hay huella, solo para ese certificado exacto.
/// </summary>
public static class FabricaHttpBioStar
{
    public static HttpClient CrearCliente(OpcionesBioStar opciones)
    {
        var cliente = new HttpClient(CrearManejador(opciones), disposeHandler: true);

        // La barra final es imprescindible para combinar rutas relativas.
        cliente.BaseAddress = new Uri(opciones.UrlBase.TrimEnd('/') + "/");
        cliente.Timeout = TimeSpan.FromSeconds(opciones.TimeoutSegundos);
        cliente.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return cliente;
    }

    private static HttpMessageHandler CrearManejador(OpcionesBioStar opciones)
    {
        var manejador = new HttpClientHandler();

        if (!opciones.AceptarCertificadoAutofirmado) return manejador;

        var hostEsperado = new Uri(opciones.UrlBase).Host;
        var huellaEsperada = opciones.HuellaCertificado?.Replace(":", "").Trim();

        manejador.ServerCertificateCustomValidationCallback =
            (peticion, certificado, cadena, errores) =>
            {
                if (errores == SslPolicyErrors.None) return true;
                if (!string.Equals(peticion.RequestUri?.Host, hostEsperado, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (certificado == null) return false;

                if (!string.IsNullOrWhiteSpace(huellaEsperada))
                    return string.Equals(CalcularHuella(certificado), huellaEsperada, StringComparison.OrdinalIgnoreCase);

                return true;
            };

        return manejador;
    }

    private static string CalcularHuella(X509Certificate2 certificado)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(certificado.RawData));
    }
}

// =============================== Gestor de sesion ===============================

/// <summary>
/// Mantiene viva la sesion contra BioStar 2. La cabecera bs-session-id del
/// login se exige en cada llamada; la sesion caduca sin avisar, asi que ante
/// un 401 se renueva y se reintenta una sola vez. Singleton con semaforo para
/// que peticiones simultaneas no disparen logins en paralelo.
/// </summary>
public class GestorSesion
{
    public const string CabeceraSesion = "bs-session-id";

    private HttpClient _http;
    private readonly OpcionesBioStar _opciones;
    private readonly ILogger<GestorSesion> _log;
    private readonly SemaphoreSlim _cerrojo = new(1, 1);
    private string _sesionId;

    public GestorSesion(IOptions<OpcionesBioStar> opciones, ILogger<GestorSesion> log)
    {
        _opciones = opciones.Value;
        _log = log;
        _http = FabricaHttpBioStar.CrearCliente(_opciones);
    }

    public string SesionId => _sesionId;

    /// <summary>
    /// Cambia en caliente el servidor al que se apunta (PUT /api/v1/config/biostar):
    /// HttpClient prohibe cambiar BaseAddress, asi que se crea cliente nuevo y la
    /// sesion anterior se descarta para re-loguear contra el nuevo servidor.
    /// </summary>
    public async Task ActualizarConexionAsync(string urlBase, string usuario, string password, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(urlBase))
            throw new ArgumentException("La URL base de BioStar no puede quedar vacia.", nameof(urlBase));

        var normalizada = urlBase.Trim().TrimEnd('/');
        if (!Uri.TryCreate(normalizada, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw new ExcepcionValidacion("urlBase",
                "BioStar:UrlBase debe ser una URL absoluta, por ejemplo https://172.17.0.100.");

        _opciones.UrlBase = normalizada;
        if (usuario != null) _opciones.Usuario = usuario;
        if (password != null) _opciones.Password = password;

        var nuevo = FabricaHttpBioStar.CrearCliente(_opciones);

        await _cerrojo.WaitAsync(ct);
        try
        {
            _http = nuevo;
            _sesionId = null;
        }
        finally { _cerrojo.Release(); }

        _log.LogInformation("Conexion con BioStar actualizada a {Url} (usuario {Usuario}).",
            normalizada, _opciones.Usuario);
    }

    /// <summary>Ante un 401 renueva la sesion y reintenta una vez.</summary>
    public async Task<HttpResponseMessage> EnviarAsync(Func<HttpRequestMessage> construirPeticion, CancellationToken ct)
    {
        var sesion = await ObtenerSesionAsync(null, ct);
        var respuesta = await EnviarConSesionAsync(construirPeticion, sesion, ct);

        if (respuesta.StatusCode != HttpStatusCode.Unauthorized) return respuesta;

        _log.LogInformation("BioStar respondio 401: sesion caducada. Renovando y reintentando.");
        respuesta.Dispose();
        var sesionNueva = await ObtenerSesionAsync(sesion, ct);
        return await EnviarConSesionAsync(construirPeticion, sesionNueva, ct);
    }

    private async Task<HttpResponseMessage> EnviarConSesionAsync(
        Func<HttpRequestMessage> construirPeticion, string sesion, CancellationToken ct)
    {
        var peticion = construirPeticion();
        peticion.Headers.Remove(CabeceraSesion);
        peticion.Headers.Add(CabeceraSesion, sesion);

        try
        {
            return await _http.SendAsync(peticion, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new ExcepcionBioStar(
                $"No se pudo contactar con BioStar en {_opciones.UrlBase}. " +
                "Comprueba que el servidor esta encendido y accesible desde esta maquina.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ExcepcionBioStar(
                $"BioStar no respondio en {_opciones.TimeoutSegundos} segundos.", ex);
        }
    }

    private async Task<string> ObtenerSesionAsync(string sesionCaducada, CancellationToken ct)
    {
        var actual = _sesionId;
        if (sesionCaducada == null && !string.IsNullOrEmpty(actual)) return actual;

        await _cerrojo.WaitAsync(ct);
        try
        {
            actual = _sesionId;
            if (!string.IsNullOrEmpty(actual) &&
                !string.Equals(actual, sesionCaducada, StringComparison.Ordinal))
                return actual;

            _sesionId = await IniciarSesionAsync(ct);
            return _sesionId;
        }
        finally { _cerrojo.Release(); }
    }

    private async Task<string> IniciarSesionAsync(CancellationToken ct)
    {
        _log.LogInformation("Iniciando sesion en BioStar {Url} como {Usuario}.",
            _opciones.UrlBase, _opciones.Usuario);

        var cuerpo = new Dictionary<string, object>
        {
            ["User"] = new Dictionary<string, object>
            {
                ["login_id"] = _opciones.Usuario,
                ["password"] = _opciones.Password
            }
        };

        using var peticion = new HttpRequestMessage(HttpMethod.Post, "api/login");
        peticion.Content = ContenidoJson.Crear(cuerpo);

        HttpResponseMessage respuesta;
        try
        {
            respuesta = await _http.SendAsync(peticion, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new ExcepcionBioStar(
                $"No se pudo contactar con BioStar en {_opciones.UrlBase}. " +
                "Revisa la IP, el certificado y que la maquina este en la misma red.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ExcepcionBioStar(
                $"BioStar no respondio al login en {_opciones.TimeoutSegundos} segundos.", ex);
        }

        using (respuesta)
        {
            var detalle = await LeerErrorAsync(respuesta);

            if (respuesta.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest)
                throw new ExcepcionBioStar($"BioStar rechazo el login. {detalle.Mensaje}",
                    detalle.Codigo, (int)respuesta.StatusCode);

            if (!respuesta.IsSuccessStatusCode)
                throw new ExcepcionBioStar(
                    $"El login en BioStar fallo con codigo {(int)respuesta.StatusCode}. {detalle.Mensaje}",
                    detalle.Codigo, (int)respuesta.StatusCode);

            if (!respuesta.Headers.TryGetValues(CabeceraSesion, out var valores))
                throw new ExcepcionBioStar(
                    "BioStar acepto el login pero no devolvio la cabecera bs-session-id.");

            var sesion = valores.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(sesion))
                throw new ExcepcionBioStar("BioStar devolvio una cabecera bs-session-id vacia.");

            _log.LogInformation("Sesion de BioStar establecida.");
            return sesion;
        }
    }

    private sealed record ErrorBioStar(string Codigo, string Mensaje);

    private static async Task<ErrorBioStar> LeerErrorAsync(HttpResponseMessage respuesta)
    {
        string texto = null;
        try
        {
            texto = await respuesta.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(texto))
                return new ErrorBioStar(null, "BioStar no devolvio ningun detalle.");

            using var documento = JsonDocument.Parse(texto);
            if (documento.RootElement.TryGetProperty("Response", out var nodo) &&
                nodo.TryGetProperty("code", out var codigo) &&
                nodo.TryGetProperty("message", out var mensaje))
            {
                return new ErrorBioStar(
                    codigo.ToString(),
                    $"{mensaje.GetString()} (codigo {codigo.ToString()}).");
            }
        }
        catch (JsonException) { /* cuerpo no-JSON: se devuelve recortado */ }

        var recorte = texto is { Length: > 300 } ? texto[..300] : texto;
        return new ErrorBioStar(null, $"Respuesta de BioStar: {recorte}");
    }
}

// ================================ Cliente BioStar ================================

/// <summary>
/// Acceso a la API REST de BioStar 2. Unica clase que conoce sus rutas y el
/// formato de sus mensajes; hacia arriba solo expone modelos de dominio.
/// </summary>
public class ClienteBioStar
{
    private readonly GestorSesion _sesion;
    private readonly OpcionesBioStar _opciones;
    private readonly ILogger<ClienteBioStar> _log;

    private IReadOnlyDictionary<string, string> _catalogoEventos;
    private readonly SemaphoreSlim _cerrojoCatalogo = new(1, 1);

    public ClienteBioStar(GestorSesion sesion, IOptions<OpcionesBioStar> opciones, ILogger<ClienteBioStar> log)
    {
        _sesion = sesion;
        _opciones = opciones.Value;
        _log = log;
    }

    // ------------------------------ Conexion ------------------------------

    public async Task<bool> ComprobarConexionAsync(CancellationToken ct)
    {
        try
        {
            await ObtenerJsonAsync(HttpMethod.Get, "api/devices", null, ct);
            return true;
        }
        catch (ExcepcionBioStar ex)
        {
            _log.LogWarning(ex, "La comprobacion de conexion con BioStar fallo.");
            return false;
        }
    }

    public async Task<IReadOnlyList<Dispositivo>> ListarDispositivosAsync(CancellationToken ct)
    {
        using var documento = await ObtenerJsonAsync(HttpMethod.Get, "api/devices", null, ct);
        return Mapeadores.Filas(documento.RootElement, "DeviceCollection")
            .Select(f => ADispositivo(f, _opciones.ModelosConVisualFace))
            .ToList();
    }

    public async Task<IReadOnlyList<ReferenciaNombrada>> ListarPuertasAsync(CancellationToken ct) =>
        await ListarReferenciasAsync("api/doors", "DoorCollection", ct);

    public async Task<IReadOnlyList<ReferenciaNombrada>> ListarHorariosAsync(CancellationToken ct) =>
        await ListarReferenciasAsync("api/schedules", "ScheduleCollection", ct);

    public async Task<IReadOnlyList<ReferenciaNombrada>> ListarNivelesAccesoAsync(CancellationToken ct) =>
        await ListarReferenciasAsync("api/access_levels", "AccessLevelCollection", ct);

    public async Task<IReadOnlyList<ReferenciaNombrada>> ListarGruposAccesoAsync(CancellationToken ct) =>
        await ListarReferenciasAsync("api/access_groups", "AccessGroupCollection", ct);

    // ------------------------------- Usuarios -------------------------------

    public async Task<Pagina<Persona>> BuscarPersonasAsync(string texto, int desplazamiento, int limite, CancellationToken ct)
    {
        var consulta = new Dictionary<string, object>
        {
            ["limit"] = limite,
            ["offset"] = desplazamiento
        };

        if (!string.IsNullOrWhiteSpace(texto))
        {
            consulta["conditions"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["column"] = "name",
                    ["operator"] = 2,              // "contiene"
                    ["values"] = new[] { texto.Trim() }
                }
            };
        }

        var cuerpo = new Dictionary<string, object> { ["Query"] = consulta };

        using var documento = await EnviarJsonAsync(HttpMethod.Post, "api/v2/users/search", cuerpo, ct);
        var raiz = documento.RootElement;
        return new Pagina<Persona>(
            Mapeadores.Filas(raiz, "UserCollection").Select(APersona).ToList(),
            Mapeadores.Total(raiz, "UserCollection"),
            desplazamiento, limite);
    }

    public async Task<Persona> ObtenerPersonaAsync(string personaId, CancellationToken ct)
    {
        var respuesta = await EnviarAsync(HttpMethod.Get, $"api/users?id={Uri.EscapeDataString(personaId)}",
            null, ct, permitirNoEncontrado: true);
        if (respuesta == null) return null;

        using (respuesta)
        using (var documento = await LeerDocumentoAsync(respuesta, ct))
        {
            if (!documento.RootElement.TryGetProperty("User", out var nodo)) return null;
            return APersona(nodo);
        }
    }

    /// <summary>
    /// Analiza una foto: PUT api/users/check/upload_picture con template_ex_picture.
    /// Devuelve el recorte + plantillas, o null cuando no detecta rostro
    /// (BioStar responde 400 con codigo 30008 y eso es una respuesta legitima).
    /// </summary>
    public async Task<RostroDetectado> DetectarRostroAsync(string imagenBase64, CancellationToken ct)
    {
        var cuerpo = new Dictionary<string, object> { ["template_ex_picture"] = imagenBase64 };

        var respuesta = await EnviarAsync(HttpMethod.Put, "api/users/check/upload_picture",
            cuerpo, ct, permitirNoEncontrado: false, validarRespuestaBioStar: false,
            estadosTolerados: [HttpStatusCode.BadRequest]);

        using (respuesta)
        using (var documento = await LeerDocumentoAsync(respuesta, ct))
        {
            var raiz = documento.RootElement;

            var imagen = Mapeadores.Texto(raiz, "image");
            if (string.IsNullOrWhiteSpace(imagen))
            {
                _log.LogInformation("BioStar no detecto rostro en la imagen enviada.");
                return null;
            }

            var rostro = new RostroDetectado
            {
                ImagenNormalizada = imagen,
                Plantilla = Mapeadores.Texto(raiz, "image_template"),
                PlantillaSecundaria = Mapeadores.Texto(raiz, "image_template_2")
            };

            if (!rostro.TienePlantillas)
                _log.LogWarning(
                    "BioStar detecto el rostro pero no devolvio plantillas biometricas. " +
                    "La persona se creara sin poder identificarse en el terminal.");

            return rostro;
        }
    }

    public async Task<string> CrearPersonaAsync(Persona persona, RostroDetectado rostro, CancellationToken ct)
    {
        // BioStar no autoasigna ids: si falta user_id responde 400 (codigo 131073).
        if (string.IsNullOrWhiteSpace(persona.Id))
        {
            persona.Id = await ObtenerSiguienteIdAsync(ct);
            _log.LogInformation("BioStar no autoasigna id: se usara el {Id} para {Nombre}.",
                persona.Id, persona.Nombre);
        }

        var cuerpo = new Dictionary<string, object> { ["User"] = ConstruirPersona(persona, rostro) };

        using var documento = await EnviarJsonAsync(HttpMethod.Post, "api/users", cuerpo, ct);
        if (documento.RootElement.TryGetProperty("User", out var nodo))
        {
            var id = Mapeadores.Texto(nodo, "user_id");
            if (!string.IsNullOrWhiteSpace(id)) return id;
        }

        if (!string.IsNullOrWhiteSpace(persona.Id)) return persona.Id;

        var coincidencia = (await BuscarPersonasAsync(persona.Nombre, 0, 5, ct)).Elementos
            .FirstOrDefault(u => string.Equals(u.Nombre, persona.Nombre, StringComparison.Ordinal));

        if (coincidencia == null)
            throw new ExcepcionBioStar(
                "BioStar acepto el alta pero no devolvio el identificador de la persona creada.");

        return coincidencia.Id;
    }

    public async Task ActualizarPersonaAsync(Persona persona, RostroDetectado rostro, CancellationToken ct)
    {
        var cuerpo = new Dictionary<string, object> { ["User"] = ConstruirPersona(persona, rostro) };
        var ruta = $"api/users?id={Uri.EscapeDataString(persona.Id)}";
        await EjecutarSinRespuestaAsync(HttpMethod.Put, ruta, cuerpo, ct);
    }

    public async Task EliminarPersonaAsync(string personaId, CancellationToken ct)
    {
        // BioStar espera los ids en la query, no en el cuerpo.
        await EjecutarSinRespuestaAsync(HttpMethod.Delete, $"api/users?id={Uri.EscapeDataString(personaId)}",
            null, ct);
    }

    private Dictionary<string, object> ConstruirPersona(Persona persona, RostroDetectado rostro)
    {
        var payload = new Dictionary<string, object> { ["name"] = persona.Nombre };

        if (!string.IsNullOrWhiteSpace(persona.Id)) payload["user_id"] = persona.Id;
        if (!string.IsNullOrWhiteSpace(persona.Email)) payload["email"] = persona.Email;
        if (!string.IsNullOrWhiteSpace(persona.Telefono)) payload["phone"] = persona.Telefono;
        if (!string.IsNullOrWhiteSpace(persona.FotoBase64)) payload["photo"] = persona.FotoBase64;

        payload["disabled"] = persona.Deshabilitado;

        // Sin grupo BioStar responde 600 "User Group doesn't exist".
        payload["user_group_id"] = ConstruirGrupoUsuario(persona.GrupoUsuarioId);

        // Ambas fechas son obligatorias: si falta alguna responde 800 "Failed
        // to execute Database query".
        payload["start_datetime"] = AFechaBioStar(persona.FechaInicio ?? DateTime.Today);
        payload["expiry_datetime"] = AFechaBioStar(persona.FechaExpiracion ?? _opciones.ExpiracionPorDefecto);

        if (persona.GruposAcceso.Count > 0)
        {
            payload["access_groups"] = persona.GruposAcceso
                .Select(g => (object)new Dictionary<string, object> { ["id"] = g.Id })
                .ToArray();
        }

        if (rostro != null) payload["credentials"] = ConstruirCredencialFacial(rostro);

        return payload;
    }

    /// <summary>
    /// El rostro va en credentials. Formato de visualFaces tomado de lo que
    /// envia la propia consola web de BioStar 2.9 (no aparece en el swagger).
    /// Con modo Face se usa la plantilla clasica del terminal infrarrojo.
    /// </summary>
    private Dictionary<string, object> ConstruirCredencialFacial(RostroDetectado rostro)
    {
        var credenciales = new Dictionary<string, object>();

        if (_opciones.UsaFaceClasica)
        {
            credenciales["faces"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["raw_image"] = rostro.ImagenNormalizada,
                    ["flag"] = "0",
                    ["templates"] = PlantillasClasicas(rostro)
                }
            };
            return credenciales;
        }

        credenciales["visualFaces"] = new object[]
        {
            new Dictionary<string, object>
            {
                ["flag"] = "1",
                ["template_ex_normalized_image"] = rostro.ImagenNormalizada,
                ["templates"] = PlantillasVisuales(rostro)
            }
        };
        return credenciales;
    }

    private static object[] PlantillasVisuales(RostroDetectado rostro)
    {
        var lista = new List<object>();
        if (!string.IsNullOrWhiteSpace(rostro.Plantilla))
        {
            lista.Add(new Dictionary<string, object>
            {
                ["credential_bin_type"] = "5",
                ["template_ex"] = rostro.Plantilla
            });
        }
        if (!string.IsNullOrWhiteSpace(rostro.PlantillaSecundaria))
        {
            lista.Add(new Dictionary<string, object>
            {
                ["credential_bin_type"] = "9",
                ["template_ex"] = rostro.PlantillaSecundaria
            });
        }
        return lista.ToArray();
    }

    private static object[] PlantillasClasicas(RostroDetectado rostro) =>
        string.IsNullOrWhiteSpace(rostro.Plantilla)
            ? Array.Empty<object>()
            : [new Dictionary<string, object> { ["template"] = rostro.Plantilla }];

    /// <summary>Siguiente id libre: el mayor numerico en uso mas uno.</summary>
    private async Task<string> ObtenerSiguienteIdAsync(CancellationToken ct)
    {
        var cuerpo = new Dictionary<string, object>
        {
            ["Query"] = new Dictionary<string, object> { ["limit"] = 1000, ["offset"] = 0 }
        };

        var mayor = 0;
        using (var documento = await EnviarJsonAsync(HttpMethod.Post, "api/v2/users/search", cuerpo, ct))
        {
            foreach (var fila in Mapeadores.Filas(documento.RootElement, "UserCollection"))
            {
                var id = Mapeadores.Texto(fila, "user_id");
                if (id != null && int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numero))
                    mayor = Math.Max(mayor, numero);
            }
        }
        return (mayor + 1).ToString(CultureInfo.InvariantCulture);
    }

    private Dictionary<string, object> ConstruirGrupoUsuario(string grupoUsuarioId)
    {
        var valor = string.IsNullOrWhiteSpace(grupoUsuarioId)
            ? _opciones.GrupoUsuarioPorDefecto
            : grupoUsuarioId.Trim();
        if (string.IsNullOrWhiteSpace(valor)) valor = "1";

        return int.TryParse(valor, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numerico)
            ? new Dictionary<string, object> { ["id"] = numerico }
            : new Dictionary<string, object> { ["id"] = valor };
    }

    // ------------------------------- Eventos -------------------------------

    public async Task<IReadOnlyList<Evento>> BuscarEventosAsync(
        DateTime desde, DateTime hasta, string personaId, int limite, CancellationToken ct)
    {
        var condiciones = new List<object>
        {
            new Dictionary<string, object>
            {
                ["column"] = "datetime",
                ["operator"] = 3,           // "entre"
                ["values"] = new[] { AFechaBioStar(desde), AFechaBioStar(hasta) }
            }
        };

        if (!string.IsNullOrWhiteSpace(personaId))
        {
            condiciones.Add(new Dictionary<string, object>
            {
                ["column"] = "user_id.user_id",
                ["operator"] = 0,           // "igual"
                ["values"] = new[] { personaId.Trim() }
            });
        }

        var cuerpo = new Dictionary<string, object>
        {
            ["Query"] = new Dictionary<string, object>
            {
                ["limit"] = limite,
                ["conditions"] = condiciones,
                ["orders"] = new[]
                {
                    new Dictionary<string, object> { ["column"] = "datetime", ["descending"] = true }
                }
            }
        };

        var catalogo = await ObtenerCatalogoEventosAsync(ct);

        using var documento = await EnviarJsonAsync(HttpMethod.Post, "api/events/search", cuerpo, ct);
        var eventos = Mapeadores.Filas(documento.RootElement, "EventCollection")
            .Select(f => AEvento(f, catalogo)).ToList();
        AjustarZonaHoraria(eventos);
        return eventos;
    }

    /// <summary>Catalogo codigo-&gt;nombre de /api/event_types, cacheado todo el proceso.</summary>
    private async Task<IReadOnlyDictionary<string, string>> ObtenerCatalogoEventosAsync(CancellationToken ct)
    {
        if (_catalogoEventos != null) return _catalogoEventos;

        await _cerrojoCatalogo.WaitAsync(ct);
        try
        {
            if (_catalogoEventos != null) return _catalogoEventos;

            var mapa = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                using var documento = await ObtenerJsonAsync(HttpMethod.Get, "api/event_types", null, ct);
                foreach (var fila in Mapeadores.Filas(documento.RootElement, "EventTypeCollection"))
                {
                    var codigo = Mapeadores.Texto(fila, "code");
                    var nombre = Mapeadores.Texto(fila, "name");
                    if (codigo != null && nombre != null) mapa[codigo] = nombre;
                }
                _log.LogInformation("Catalogo de tipos de evento cargado: {Total} entradas.", mapa.Count);
            }
            catch (ExcepcionBioStar ex)
            {
                _log.LogWarning(ex, "No se pudo cargar /api/event_types. Los eventos iran sin clasificar.");
            }

            _catalogoEventos = mapa;
            return mapa;
        }
        finally { _cerrojoCatalogo.Release(); }
    }

    // --------------------------- Horarios y accesos ---------------------------

    public async Task<string> CrearHorarioAsync(Horario horario, CancellationToken ct)
    {
        var cuerpo = new Dictionary<string, object>
        {
            ["Schedule"] = new Dictionary<string, object>
            {
                ["name"] = horario.Nombre,
                ["description"] = $"Creado por la API de usuarios el {DateTime.Today:yyyy-MM-dd}",
                ["start_date"] = AFechaBioStar(DateTime.Today),
                ["use_daily_iteration"] = false,
                ["days_of_iteration"] = 0,
                ["daily_schedules"] = ConstruirTramosDiarios(horario),
                ["holiday_schedules"] = Array.Empty<object>()
            }
        };

        return (await CrearYDevolverIdAsync("api/schedules", cuerpo, horario.Nombre,
            "api/schedules", "ScheduleCollection", ct)).Id;
    }

    private static object[] ConstruirTramosDiarios(Horario horario)
    {
        const int MinutosDelDia = 24 * 60;
        var inicio = (int)horario.HoraEntrada.TotalMinutes;
        var fin = (int)horario.HoraSalida.TotalMinutes;

        var porDia = new SortedDictionary<int, List<object>>();

        void Anadir(int indiceDia, int desdeMin, int hastaMin)
        {
            if (hastaMin <= desdeMin) return;
            if (!porDia.TryGetValue(indiceDia, out var lista))
                porDia[indiceDia] = lista = new List<object>();
            lista.Add(new Dictionary<string, object>
            {
                ["start_time"] = desdeMin,
                ["end_time"] = hastaMin
            });
        }

        foreach (var dia in horario.Dias)
        {
            var indice = (int)dia;   // 0=domingo .. 6=sabado

            if (horario.CruzaMedianoche)
            {
                // Turno nocturno: no cabe en un tramo (end > start), se parte en dos.
                Anadir(indice, inicio, MinutosDelDia);
                Anadir((indice + 1) % 7, 0, fin);
            }
            else
            {
                Anadir(indice, inicio, fin);
            }
        }

        return porDia.Select(par => (object)new Dictionary<string, object>
        {
            ["day_index"] = par.Key,
            ["time_segments"] = par.Value.ToArray()
        }).ToArray();
    }

    public async Task<string> CrearNivelAccesoAsync(string nombre, string horarioId,
        IEnumerable<string> puertaIds, CancellationToken ct)
    {
        var puertas = puertaIds.Select(id => (object)new Dictionary<string, object> { ["id"] = id }).ToArray();

        var cuerpo = new Dictionary<string, object>
        {
            ["AccessLevel"] = new Dictionary<string, object>
            {
                ["name"] = nombre,
                ["description"] = "Creado por la API de usuarios",
                ["access_level_items"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["schedule_id"] = new Dictionary<string, object> { ["id"] = horarioId },
                        ["doors"] = puertas
                    }
                }
            }
        };

        return (await CrearYDevolverIdAsync("api/access_levels", cuerpo, nombre,
            "api/access_levels", "AccessLevelCollection", ct)).Id;
    }

    public async Task<string> CrearGrupoAccesoAsync(string nombre, string nivelAccesoId, CancellationToken ct)
    {
        var cuerpo = new Dictionary<string, object>
        {
            ["AccessGroup"] = new Dictionary<string, object>
            {
                ["name"] = nombre,
                ["access_levels"] = new object[]
                {
                    new Dictionary<string, object> { ["id"] = nivelAccesoId }
                },
                ["users"] = Array.Empty<object>(),
                ["user_groups"] = Array.Empty<object>()
            }
        };

        return (await CrearYDevolverIdAsync("api/access_groups", cuerpo, nombre,
            "api/access_groups", "AccessGroupCollection", ct)).Id;
    }

    // ------------------------------ Utilidades ------------------------------

    private async Task<ReferenciaNombrada> CrearYDevolverIdAsync(string ruta, object cuerpo,
        string nombreCreado, string rutaListado, string nombreColeccion, CancellationToken ct)
    {
        using (var documento = await EnviarJsonAsync(HttpMethod.Post, ruta, cuerpo, ct))
        {
            if (documento.RootElement.TryGetProperty(RutaNodo(ruta), out var nodo))
            {
                var id = Mapeadores.Texto(nodo, "id");
                if (!string.IsNullOrWhiteSpace(id)) return new ReferenciaNombrada(id, nombreCreado);
            }
        }

        var creado = (await ListarReferenciasAsync(rutaListado, nombreColeccion, ct))
            .FirstOrDefault(r => string.Equals(r.Nombre?.Trim(), nombreCreado?.Trim(), StringComparison.OrdinalIgnoreCase));

        if (creado == null)
            throw new ExcepcionBioStar(
                $"BioStar acepto la creacion de '{nombreCreado}' pero no fue posible recuperar su identificador.");

        return creado;
    }

    private static string RutaNodo(string ruta) => ruta switch
    {
        "api/schedules" => "Schedule",
        "api/access_levels" => "AccessLevel",
        "api/access_groups" => "AccessGroup",
        _ => "Object"
    };

    private async Task<IReadOnlyList<ReferenciaNombrada>> ListarReferenciasAsync(
        string ruta, string nombreColeccion, CancellationToken ct)
    {
        using var documento = await ObtenerJsonAsync(HttpMethod.Get, ruta, null, ct);
        return Mapeadores.Filas(documento.RootElement, nombreColeccion)
            .Select(f => new ReferenciaNombrada(Mapeadores.Texto(f, "id"), Mapeadores.Texto(f, "name")))
            .Where(r => r.Id != null)
            .ToList();
    }

    private Dispositivo ADispositivo(JsonElement fila, IEnumerable<string> modelosConVisualFace)
    {
        var tipo = Mapeadores.Referencia(fila, "device_type_id");

        var dispositivo = new Dispositivo
        {
            Id = Mapeadores.Texto(fila, "id"),
            Nombre = Mapeadores.Texto(fila, "name") ?? "",
            TipoId = tipo?.Id,
            TipoNombre = tipo?.Nombre,
            Estado = Mapeadores.Texto(fila, "status")
        };

        dispositivo.SoportaRostroDesdeImagen = modelosConVisualFace is not null && dispositivo.TipoNombre is not null &&
            modelosConVisualFace.Any(m =>
                !string.IsNullOrWhiteSpace(m) &&
                dispositivo.TipoNombre.Trim().StartsWith(m.Trim(), StringComparison.OrdinalIgnoreCase));

        return dispositivo;
    }

    private Persona APersona(JsonElement fila)
    {
        var persona = new Persona
        {
            Id = Mapeadores.Texto(fila, "user_id"),
            Nombre = Mapeadores.Texto(fila, "name") ?? "",
            Email = Mapeadores.Texto(fila, "email"),
            Telefono = Mapeadores.Texto(fila, "phone"),
            Deshabilitado = Mapeadores.Booleano(fila, "disabled"),
            FechaInicio = Mapeadores.Fecha(fila, "start_datetime"),
            FechaExpiracion = Mapeadores.Fecha(fila, "expiry_datetime")
        };

        persona.TieneRostroEnrolado =
            Mapeadores.Entero(fila, "face_count") > 0 ||
            Mapeadores.Entero(fila, "visual_face_count") > 0;

        var grupo = Mapeadores.Referencia(fila, "user_group_id");
        if (grupo != null)
        {
            persona.GrupoUsuarioId = grupo.Id;
            persona.GrupoUsuarioNombre = grupo.Nombre;
        }

        if (fila.TryGetProperty("access_groups", out var grupos) && grupos.ValueKind == JsonValueKind.Array)
        {
            foreach (var ga in grupos.EnumerateArray())
            {
                var id = Mapeadores.Texto(ga, "id");
                if (id != null) persona.GruposAcceso.Add(new ReferenciaNombrada(id, Mapeadores.Texto(ga, "name")));
            }
        }

        return persona;
    }

    private Evento AEvento(JsonElement fila, IReadOnlyDictionary<string, string> catalogo)
    {
        var dispositivo = Mapeadores.Referencia(fila, "device_id");

        string codigo = null;
        if (fila.TryGetProperty("event_type_id", out var nodoTipo))
        {
            codigo = nodoTipo.ValueKind == JsonValueKind.Object
                ? Mapeadores.Texto(nodoTipo, "code") ?? Mapeadores.Texto(nodoTipo, "id")
                : Mapeadores.Texto(fila, "event_type_id");
        }

        string nombreEvento = codigo is not null && catalogo is not null &&
            catalogo.TryGetValue(codigo, out var nombre) ? nombre : null;

        var ev = new Evento
        {
            Id = Mapeadores.Texto(fila, "id"),
            FechaHora = Mapeadores.Fecha(fila, "datetime") ?? DateTime.MinValue,
            FechaHoraServidor = Mapeadores.Fecha(fila, "server_datetime"),
            DispositivoId = dispositivo?.Id,
            DispositivoNombre = dispositivo?.Nombre,
            CodigoEvento = codigo,
            NombreEvento = nombreEvento,
            Tipo = Mapeadores.ClasificarEvento(nombreEvento)
        };

        if (fila.TryGetProperty("tna_key", out var tecla) && tecla.ValueKind != JsonValueKind.Null)
        {
            var numero = Mapeadores.Entero(fila, "tna_key");
            if (numero > 0) ev.TeclaTna = numero;
        }

        LeerPersonaDelEvento(fila, ev);
        ev.Descripcion = nombreEvento ?? $"Evento {codigo}";
        return ev;
    }

    /// <summary>
    /// El usuario del evento llega de dos formas: objeto user_id {user_id, name}
    /// o la cadena combinada user_id_name "1(Administrator)".
    /// </summary>
    private static void LeerPersonaDelEvento(JsonElement fila, Evento ev)
    {
        if (fila.TryGetProperty("user_id", out var nodo))
        {
            if (nodo.ValueKind == JsonValueKind.Object)
            {
                ev.UsuarioId = Mapeadores.Texto(nodo, "user_id") ?? Mapeadores.Texto(nodo, "id");
                ev.UsuarioNombre = Mapeadores.Texto(nodo, "name");
            }
            else if (nodo.ValueKind is JsonValueKind.String or JsonValueKind.Number)
            {
                ev.UsuarioId = nodo.ToString();
            }
        }

        var combinado = Mapeadores.Texto(fila, "user_id_name");
        if (string.IsNullOrWhiteSpace(combinado)) return;

        var abre = combinado.IndexOf('(');
        if (abre > 0 && combinado.EndsWith(')'))
        {
            if (string.IsNullOrEmpty(ev.UsuarioId)) ev.UsuarioId = combinado[..abre];
            if (string.IsNullOrEmpty(ev.UsuarioNombre))
                ev.UsuarioNombre = combinado[(abre + 1)..^1];
        }
        else if (string.IsNullOrEmpty(ev.UsuarioNombre))
        {
            ev.UsuarioNombre = combinado;
        }
    }

    // --------------------------- Fechas y zonas ---------------------------

    /// <summary>
    /// Formato que acepta BioStar: ISO con sufijo Z. Con ConvertirHoraUtc en
    /// True se convierte el rango local a UTC; sin ello se envia tal cual.
    /// Las fechas se topan a 2037: BioStar rechaza anios posteriores.
    /// </summary>
    private string AFechaBioStar(DateTime valor)
    {
        DateTime utc;

        if (_opciones.ConvertirHoraUtc)
        {
            var zona = ZonaHorariaHelper.Resolver(_opciones.ZonaHoraria);
            utc = ZonaHorariaHelper.LocalAZonaUtc(valor, zona);
        }
        else
        {
            utc = DateTime.SpecifyKind(valor, DateTimeKind.Utc);
        }

        if (utc.Year > 2037)
            utc = new DateTime(2037, 12, 31, 23, 59, 59, DateTimeKind.Utc);

        return utc.ToString("yyyy-MM-ddTHH:mm:ss.000Z", CultureInfo.InvariantCulture);
    }

    /// <summary>Si la instalacion entrega datetime en UTC real, lo lleva a la zona configurada.</summary>
    private void AjustarZonaHoraria(List<Evento> eventos)
    {
        if (!_opciones.ConvertirHoraUtc) return;

        var zona = ZonaHorariaHelper.Resolver(_opciones.ZonaHoraria);
        foreach (var ev in eventos)
        {
            ev.FechaHora = ZonaHorariaHelper.UtcAZonaLocal(
                DateTime.SpecifyKind(ev.FechaHora, DateTimeKind.Utc), zona);

            if (ev.FechaHoraServidor.HasValue)
                ev.FechaHoraServidor = ZonaHorariaHelper.UtcAZonaLocal(
                    DateTime.SpecifyKind(ev.FechaHoraServidor.Value, DateTimeKind.Utc), zona);
        }
    }

    // -------------------------- Utilidades HTTP --------------------------

    private async Task<JsonDocument> ObtenerJsonAsync(HttpMethod metodo, string ruta, object cuerpo, CancellationToken ct) =>
        await EnviarJsonAsync(metodo, ruta, cuerpo, ct);

    private async Task EjecutarSinRespuestaAsync(HttpMethod metodo, string ruta, object cuerpo, CancellationToken ct)
    {
        var documento = await EnviarJsonAsync(metodo, ruta, cuerpo, ct);
        documento.Dispose();
    }

    private async Task<JsonDocument> EnviarJsonAsync(HttpMethod metodo, string ruta, object cuerpo, CancellationToken ct)
    {
        var respuesta = await EnviarAsync(metodo, ruta, cuerpo, ct, permitirNoEncontrado: false);
        using (respuesta) return await LeerDocumentoAsync(respuesta, ct);
    }

    private async Task<HttpResponseMessage> EnviarAsync(HttpMethod metodo, string ruta, object cuerpo,
        CancellationToken ct, bool permitirNoEncontrado, bool validarRespuestaBioStar = true,
        HttpStatusCode[] estadosTolerados = null)
    {
        Func<HttpRequestMessage> construir = () =>
        {
            var peticion = new HttpRequestMessage(metodo, ruta);
            if (cuerpo != null) peticion.Content = ContenidoJson.Crear(cuerpo);
            return peticion;
        };

        var respuesta = await _sesion.EnviarAsync(construir, ct);

        if (permitirNoEncontrado && respuesta.StatusCode == HttpStatusCode.NotFound)
        {
            respuesta.Dispose();
            return null;
        }

        var tolerado = estadosTolerados is not null && estadosTolerados.Contains(respuesta.StatusCode);

        if (!respuesta.IsSuccessStatusCode && !tolerado)
        {
            var detalle = await LeerTextoSeguroAsync(respuesta);
            var codigo = (int)respuesta.StatusCode;
            respuesta.Dispose();
            throw new ExcepcionBioStar($"BioStar respondio {codigo} a {metodo} {ruta}. {detalle}".TrimEnd(),
                null, codigo);
        }

        if (tolerado) return respuesta;

        if (validarRespuestaBioStar)
            await ValidarRespuestaBioStarAsync(respuesta, metodo, ruta);

        return respuesta;
    }

    /// <summary>
    /// BioStar puede responder 200 y aun asi haber fallado: lo indica en
    /// Response.code, donde "0" es exito. El texto se relee y se repone en
    /// memoria para quien venga despues.
    /// </summary>
    private static async Task ValidarRespuestaBioStarAsync(HttpResponseMessage respuesta,
        HttpMethod metodo, string ruta)
    {
        var texto = await respuesta.Content.ReadAsStringAsync();

        var tipoAnterior = respuesta.Content.Headers.ContentType;
        respuesta.Content = new StringContent(texto);
        if (tipoAnterior != null) respuesta.Content.Headers.ContentType = tipoAnterior;

        if (string.IsNullOrWhiteSpace(texto)) return;

        string codigo = null, mensaje = null;
        try
        {
            using var documento = JsonDocument.Parse(texto);
            if (!documento.RootElement.TryGetProperty("Response", out var nodo)) return;
            codigo = Mapeadores.Texto(nodo, "code");
            mensaje = Mapeadores.Texto(nodo, "message");
        }
        catch (JsonException)
        {
            throw new ExcepcionBioStar(
                $"BioStar devolvio una respuesta que no es JSON valido en {metodo} {ruta}.");
        }

        if (codigo == null || codigo == "0") return;

        throw new ExcepcionBioStar(
            $"BioStar rechazo {metodo} {ruta}: {mensaje ?? "sin mensaje"} (codigo {codigo}).",
            codigo, (int)respuesta.StatusCode);
    }

    private static async Task<JsonDocument> LeerDocumentoAsync(HttpResponseMessage respuesta, CancellationToken ct)
    {
        var flujo = await respuesta.Content.ReadAsStreamAsync(ct);
        try
        {
            return await JsonDocument.ParseAsync(flujo, cancellationToken: ct);
        }
        catch (JsonException ex)
        {
            throw new ExcepcionBioStar("BioStar devolvio una respuesta que no es JSON valido.", ex);
        }
        finally
        {
            flujo.Dispose();
        }
    }

    private static async Task<string> LeerTextoSeguroAsync(HttpResponseMessage respuesta)
    {
        try
        {
            var texto = await respuesta.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(texto)) return "";
            return texto.Length > 500 ? texto[..500] : texto;
        }
        catch
        {
            return "";
        }
    }
}
