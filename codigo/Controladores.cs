using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ApiBioStarPura;

// ================================ Salud ================================

/// <summary>Comprobacion de estado. Es lo unico publico de la API.</summary>
[ApiController]
[Route("api/v1/salud")]
public class SaludController : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Comprobar(
        [FromServices] GestorSesion sesion,
        [FromServices] IOptions<OpcionesBioStar> opciones,
        CancellationToken ct)
    {
        var o = opciones.Value;
        var zona = ZonaHorariaHelper.Resolver(o.ZonaHoraria);

        // Sonda rapida (3 s): responde si BioStar esta encendido, sin login.
        var enPunto = await ProbeHost(new Uri(o.UrlBase), TimeSpan.FromSeconds(3), ct);

        return Ok(new
        {
            estado = "arriba",
            api = "ApiBioStarPura",
            maquina = Environment.MachineName,
            horaLocalServidor = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            biostar = new
            {
                url = o.UrlBase,
                redAlcanzable = enPunto,
                sesionEstablecida = !string.IsNullOrEmpty(sesion.SesionId)
            }
        });
    }

    private static async Task<bool> ProbeHost(Uri destino, TimeSpan espera, CancellationToken ct)
    {
        try
        {
            var puerto = destino.Port > 0
                ? destino.Port
                : (string.Equals(destino.Scheme, "https", StringComparison.OrdinalIgnoreCase) ? 443 : 80);

            using var cliente = new System.Net.Sockets.TcpClient();
            var tarea = cliente.ConnectAsync(destino.Host, puerto);
            var termino = await Task.WhenAny(tarea, Task.Delay(espera, ct));
            return termino == tarea && cliente.Connected;
        }
        catch
        {
            return false;
        }
    }
}

// ============================= Configuracion =============================

/// <summary>
/// Conexion con el servidor BioStar 2. Solo la clave maestra la consulta o
/// cambia; una clave externa de escritura recibe 403 aqui.
/// </summary>
[ApiController]
[Route("api/v1/config/biostar")]
public class ConfigController : ControllerBase
{
    private readonly ClienteBioStar _cliente;
    private readonly GestorSesion _sesion;
    private readonly OpcionesBioStar _opciones;
    private readonly IConfiguration _configuracion;

    public ConfigController(ClienteBioStar cliente, GestorSesion sesion,
        IOptions<OpcionesBioStar> opciones, IConfiguration configuracion)
    {
        _cliente = cliente;
        _sesion = sesion;
        _opciones = opciones.Value;
        _configuracion = configuracion;
    }

    [HttpGet]
    public async Task<IActionResult> Obtener(CancellationToken ct)
    {
        if (!ApiKeyMiddleware.VinoConMaestra(HttpContext))
            return ForbidDetalle("Solo la clave maestra puede ver o cambiar la configuracion.");

        var zonaEfectiva = ZonaHorariaHelper.Resolver(_opciones.ZonaHoraria);

        return Ok(new VistaConfigBioStar
        {
            UrlBase = _opciones.UrlBase,
            Usuario = _opciones.Usuario,
            TienePassword = !string.IsNullOrEmpty(_opciones.Password),
            ZonaHoraria = _opciones.ZonaHoraria,
            ZonaEfectiva = zonaEfectiva.Id,
            Desfase = ZonaHorariaHelper.DescribirDesfase(zonaEfectiva),
            ConvertirHoraUtc = _opciones.ConvertirHoraUtc,
            TimeoutSegundos = _opciones.TimeoutSegundos,
            AceptarCertificadoAutofirmado = _opciones.AceptarCertificadoAutofirmado,
            HuellaCertificado = _opciones.HuellaCertificado,
            ModoEnrolamientoFacial = _opciones.ModoEnrolamientoFacial,
            GrupoUsuarioPorDefecto = _opciones.GrupoUsuarioPorDefecto
        });
    }

    /// <summary>
    /// Solo envidia los campos que se quieren cambiar; el resto se conserva.
    /// Los cambios se aplican al instante y se guardan en appsettings.json.
    /// </summary>
    [HttpPut]
    public async Task<IActionResult> Actualizar([FromBody] PeticionConfigBioStar peticion, CancellationToken ct)
    {
        if (!ApiKeyMiddleware.VinoConMaestra(HttpContext))
            return ForbidDetalle("Solo la clave maestra puede ver o cambiar la configuracion.");

        bool cambioConexion = peticion.UrlBase != null || peticion.Usuario != null || peticion.Password != null;
        bool? biostarAccesible = null;

        await _sesion.ActualizarConexionAsync(
            peticion.UrlBase ?? _opciones.UrlBase,
            peticion.Usuario ?? _opciones.Usuario,
            peticion.Password ?? _opciones.Password,
            ct);

        if (peticion.ZonaHoraria != null) _opciones.ZonaHoraria = peticion.ZonaHoraria.Trim();
        if (peticion.ConvertirHoraUtc.HasValue) _opciones.ConvertirHoraUtc = peticion.ConvertirHoraUtc.Value;
        if (peticion.TimeoutSegundos.HasValue)
        {
            if (peticion.TimeoutSegundos is < 5 or > 300)
                throw new ExcepcionValidacion("timeoutSegundos", "El timeout debe estar entre 5 y 300 segundos.");
            _opciones.TimeoutSegundos = peticion.TimeoutSegundos.Value;
            // El timeout es del HttpClient ya creado: pide un cliente nuevo.
            cambioConexion = true;
        }
        if (peticion.AceptarCertificadoAutofirmado.HasValue)
        {
            _opciones.AceptarCertificadoAutofirmado = peticion.AceptarCertificadoAutofirmado.Value;
            cambioConexion = true;
        }
        if (peticion.HuellaCertificado != null) _opciones.HuellaCertificado = peticion.HuellaCertificado.Trim();

        // Si cambio la forma de contactar, se recrea el cliente y se re-loguea.
        if (cambioConexion)
        {
            await _sesion.ActualizarConexionAsync(_opciones.UrlBase, null, null, ct);
            biostarAccesible = await _cliente.ComprobarConexionAsync(ct);
        }

        ConfiguracionPersistente.GuardarEnAppsettings(_configuracion, _opciones);

        var zona = ZonaHorariaHelper.Resolver(_opciones.ZonaHoraria);
        return Ok(new VistaConfigBioStar
        {
            UrlBase = _opciones.UrlBase,
            Usuario = _opciones.Usuario,
            TienePassword = !string.IsNullOrEmpty(_opciones.Password),
            ZonaHoraria = _opciones.ZonaHoraria,
            ZonaEfectiva = zona.Id,
            Desfase = ZonaHorariaHelper.DescribirDesfase(zona),
            ConvertirHoraUtc = _opciones.ConvertirHoraUtc,
            TimeoutSegundos = _opciones.TimeoutSegundos,
            AceptarCertificadoAutofirmado = _opciones.AceptarCertificadoAutofirmado,
            HuellaCertificado = _opciones.HuellaCertificado,
            ModoEnrolamientoFacial = _opciones.ModoEnrolamientoFacial,
            GrupoUsuarioPorDefecto = _opciones.GrupoUsuarioPorDefecto,
            BiostarAccesible = biostarAccesible
        });
    }

    private JsonResult ForbidDetalle(string mensaje) =>
        new(new { titulo = "Sin permiso", detalle = mensaje }) { StatusCode = 403 };
}

/// <summary>Persiste los valores vigentes de la seccion BioStar en appsettings.json.</summary>
public static class ConfiguracionPersistente
{
    public static void GuardarEnAppsettings(IConfiguration configuracion, OpcionesBioStar opciones)
    {
        var ruta = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        if (!File.Exists(ruta)) return;

        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ruta));
        var seccion = json?["BioStar"];
        if (seccion == null) return;

        seccion["UrlBase"] = opciones.UrlBase;
        seccion["Usuario"] = opciones.Usuario;
        seccion["TimeoutSegundos"] = opciones.TimeoutSegundos;
        seccion["AceptarCertificadoAutofirmado"] = opciones.AceptarCertificadoAutofirmado;
        seccion["HuellaCertificado"] = opciones.HuellaCertificado ?? "";
        seccion["ZonaHoraria"] = opciones.ZonaHoraria;
        seccion["ConvertirHoraUtc"] = opciones.ConvertirHoraUtc;

        File.WriteAllText(ruta, json.ToJsonString(
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }
}

// =============================== Dispositivos ===============================

/// <summary>Inventario de terminales biometricos.</summary>
[ApiController]
[Route("api/v1/dispositivos")]
public class DispositivosController(ClienteBioStar cliente) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Listar(CancellationToken ct) =>
        Ok((await cliente.ListarDispositivosAsync(ct)).Select(d => new
        {
            d.Id,
            d.Nombre,
            tipoId = d.TipoId,
            tipoNombre = d.TipoNombre,
            d.Estado,
            soportaRostroDesdeImagen = d.SoportaRostroDesdeImagen
        }));
}

// ================================ Usuarios ================================

/// <summary>Alta y mantenimiento de las personas del control de acceso.</summary>
[ApiController]
[Route("api/v1/usuarios")]
public class UsuariosController(ServicioUsuarios servicio) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Listar(
        [FromQuery] string texto, [FromQuery] int desplazamiento = 0, [FromQuery] int limite = 50,
        CancellationToken ct = default)
    {
        var pagina = await servicio.ListarAsync(texto, desplazamiento, limite, ct);
        return Ok(new
        {
            total = pagina.Total,
            desplazamiento = pagina.Desplazamiento,
            limite = pagina.Limite,
            elementos = pagina.Elementos
        });
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> Obtener(string id, CancellationToken ct) =>
        Ok(await servicio.ObtenerAsync(id, ct));

    /// <summary>Detecta el rostro en una foto sin crear nada. Util antes del alta.</summary>
    [HttpPost("validar-foto")]
    public async Task<IActionResult> ValidarFoto([FromBody] PeticionFoto peticion, CancellationToken ct)
    {
        if (peticion?.FotoBase64 == null)
            throw new ExcepcionValidacion("fotoBase64", "Envia { \"fotoBase64\": \"...\" }.");
        return Ok(await servicio.ValidarFotoAsync(peticion.FotoBase64, ct));
    }

    /// <summary>
    /// Alta con foto y horario opcional: BioStar detecta el rostro, extrae la
    /// biometria y deja a la persona lista para marcar sin ir al terminal.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Crear([FromBody] PeticionAltaPersona peticion, CancellationToken ct) =>
        Ok(await servicio.CrearAsync(peticion, ct));

    /// <summary>Modifica datos, foto (y por lo tanto biometria) o horario.</summary>
    [HttpPut("{id}")]
    public async Task<IActionResult> Actualizar(string id, [FromBody] PeticionActualizarPersona peticion, CancellationToken ct) =>
        Ok(await servicio.ActualizarAsync(id, peticion, ct));

    /// <summary>Elimina a la persona de BioStar junto con su biometria.</summary>
    [HttpDelete("{id}")]
    public async Task<IActionResult> Eliminar(string id, CancellationToken ct)
    {
        await servicio.EliminarAsync(id, ct);
        return Ok(new { eliminado = true, usuarioId = id });
    }
}

// ================================ Eventos ================================

/// <summary>Consulta de marcaciones registradas por los biometricos.</summary>
[ApiController]
[Route("api/v1/eventos")]
public class EventosController(
    ServicioEventos eventos,
    IOptions<OpcionesBioStar> opciones) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Buscar(
        [FromQuery] DateTime? desde, [FromQuery] DateTime? hasta, [FromQuery] string usuarioId,
        [FromQuery] int limite = 500, CancellationToken ct = default)
    {
        var (inicio, fin) = RangoPorDefecto(desde, hasta);
        var datos = await eventos.BuscarAsync(inicio, fin, usuarioId, limite, ct);
        return Ok(new
        {
            desde = inicio.ToString("yyyy-MM-dd HH:mm:ss"),
            hasta = fin.ToString("yyyy-MM-dd HH:mm:ss"),
            total = datos.Count,
            eventos = datos
        });
    }

    /// <summary>Marcaciones de hoy de una persona, con el resumen de la jornada.</summary>
    [HttpGet("hoy/{usuarioId}")]
    public async Task<IActionResult> ResumenDeHoy(string usuarioId, CancellationToken ct) =>
        Ok(await eventos.ResumenDeHoyAsync(usuarioId, ct));

    /// <summary>Reporte dia por dia de una persona en un rango (maximo 62 dias).</summary>
    [HttpGet("resumen")]
    public async Task<IActionResult> ResumenRango(
        [FromQuery] string usuarioId, [FromQuery] DateTime? desde, [FromQuery] DateTime? hasta,
        CancellationToken ct = default)
    {
        var (inicio, fin) = RangoPorDefecto(desde, hasta);
        return Ok(await eventos.ResumenRangoAsync(usuarioId, inicio, fin, ct));
    }

    /// <summary>Reporte general de todas las personas en un rango, con buscador.</summary>
    [HttpGet("reporte")]
    public async Task<IActionResult> ReporteGeneral(
        [FromQuery] DateTime? desde, [FromQuery] DateTime? hasta, [FromQuery] string texto,
        [FromQuery] int limite = 5000, CancellationToken ct = default)
    {
        var (inicio, fin) = RangoPorDefecto(desde, hasta);
        return Ok(await eventos.ReporteGeneralAsync(inicio, fin, texto, limite, ct));
    }

    /// <summary>Descarga las marcaciones de un rango en CSV, listo para Excel.</summary>
    [HttpGet("exportar-csv")]
    public async Task<IActionResult> ExportarCsv(
        [FromQuery] DateTime? desde, [FromQuery] DateTime? hasta, [FromQuery] string usuarioId,
        [FromQuery] int limite = 5000, CancellationToken ct = default)
    {
        var (inicio, fin) = RangoPorDefecto(desde, hasta);
        var csv = await eventos.ExportarCsvAsync(inicio, fin, usuarioId, limite, ct);
        var nombre = $"marcaciones_{inicio:yyyyMMdd}_{fin:yyyyMMdd}.csv";
        return File(csv, "text/csv", nombre);
    }

    /// <summary>
    /// Rango efectivo: lo indicado, o el dia de hoy en la zona de BioStar.
    /// El "hoy" se calcula en la zona configurada para que el corte de dia
    /// coincida con el de la consola BioStar.
    /// </summary>
    private (DateTime, DateTime) RangoPorDefecto(DateTime? desde, DateTime? hasta)
    {
        var zona = ZonaHorariaHelper.Resolver(opciones.Value.ZonaHoraria);
        var hoy = ZonaHorariaHelper.HoyEnZona(zona);
        var inicio = desde?.Date ?? hoy;
        var fin = hasta?.Date ?? hoy;
        if (fin < inicio) (inicio, fin) = (fin, inicio);
        // Dia completo: hasta la ultima tick del dia pedido.
        return (inicio, fin.AddDays(1).AddTicks(-1));
    }
}

// ================================ Claves ================================

/// <summary>
/// Claves externas temporales para consumo desde otros programas (lectura y/o
/// escritura). Solo la clave maestra puede gestionarlas; una clave externa,
/// aunque tenga escritura, recibe 403 aqui.
/// </summary>
[ApiController]
[Route("api/v1/claves")]
public class ClavesController(AlmacenLocal almacen) : ControllerBase
{
    [HttpGet]
    public IActionResult Listar()
    {
        if (!ApiKeyMiddleware.VinoConMaestra(HttpContext))
            return StatusCode(403, new { titulo = "Sin permiso", detalle = "Solo la clave maestra gestiona claves." });

        return Ok(almacen.ListarClavesExternas());
    }

    /// <summary>El secreto se devuelve UNA sola vez: copialo en ese momento.</summary>
    [HttpPost]
    public async Task<IActionResult> Crear([FromBody] PeticionCrearClave peticion, CancellationToken ct)
    {
        if (!ApiKeyMiddleware.VinoConMaestra(HttpContext))
            return StatusCode(403, new { titulo = "Sin permiso", detalle = "Solo la clave maestra gestiona claves." });

        if (!peticion.PermiteLectura && !peticion.PermiteEscritura)
            throw new ExcepcionValidacion("permiteLectura", "La clave debe permitir lectura o escritura.");

        var registro = almacen.CrearClaveExterna(peticion.Nombre, peticion.PermiteLectura,
            peticion.PermiteEscritura, out var claveEnClaro);

        return Ok(new RespuestaClave
        {
            Id = registro.Id,
            Nombre = registro.Nombre,
            Clave = claveEnClaro,
            PermiteLectura = registro.PermiteLectura,
            PermiteEscritura = registro.PermiteEscritura,
            Creada = registro.Creada
        });
    }

    /// <summary>Revoca una clave externa. Es inmediato.</summary>
    [HttpDelete("{id:int}")]
    public IActionResult Eliminar(int id)
    {
        if (!ApiKeyMiddleware.VinoConMaestra(HttpContext))
            return StatusCode(403, new { titulo = "Sin permiso", detalle = "Solo la clave maestra gestiona claves." });

        if (!almacen.EliminarClaveExterna(id))
            throw new ExcepcionNoEncontrado($"No existe la clave externa {id}.");
        return Ok(new { revocada = true, id });
    }
}
