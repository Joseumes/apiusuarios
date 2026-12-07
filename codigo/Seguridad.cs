using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace ApiBioStarPura;

// ========================== Proveedor de clave maestra ==========================

/// <summary>
/// Contiene la clave maestra de la API. Es un singleton: Program la carga al
/// arrancar (de appsettings, de variable de entorno, o generada la primera vez)
/// y el middleware la lee de aqui.
/// </summary>
public class ProveedoraClaveMaestra
{
    public string Clave { get; set; } = "";
}

// ========================= Manejador global de errores =========================

/// <summary>
/// Traduce las excepciones a respuestas ProblemDetails (RFC 7807):
/// siempre la misma forma y un mensaje util en vez de una pila de excepciones.
/// </summary>
public class ManejadorErroresMiddleware(RequestDelegate siguiente, ILogger<ManejadorErroresMiddleware> log)
{
    private static readonly JsonSerializerOptions JsonProblema = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    public async Task InvokeAsync(HttpContext contexto)
    {
        try
        {
            await siguiente(contexto);
        }
        catch (ExcepcionValidacion ex)
        {
            await EscribirProblema(contexto, 400, "Solicitud invalida", ex.Message, ex.Campo);
        }
        catch (ExcepcionNoEncontrado ex)
        {
            await EscribirProblema(contexto, 404, "No encontrado", ex.Message, null);
        }
        catch (ExcepcionBioStar ex)
        {
            log.LogError(ex, "Fallo la llamada a BioStar en {Ruta}.", contexto.Request.Path);
            // Un error de BioStar no es error de la API: la API traduce a 502/504.
            var estado = ex.CodigoHttp is >= 400 and < 500 ? 502 : 504;
            await EscribirProblema(contexto, estado, "Fallo en el servidor BioStar", ex.Message, null,
                ex.CodigoBioStar != null ? $"codigo {ex.CodigoBioStar}" : null);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Error no previsto en {Ruta}.", contexto.Request.Path);
            await EscribirProblema(contexto, 500, "Error interno", ex.Message, null);
        }
    }

    private static async Task EscribirProblema(HttpContext contexto, int estado, string titulo,
        string detalle, string campo, string extra = null)
    {
        if (contexto.Response.HasStarted) return;

        contexto.Response.StatusCode = estado;
        contexto.Response.ContentType = "application/problem+json";

        var problema = new Dictionary<string, object>
        {
            ["type"] = "about:blank",
            ["title"] = titulo,
            ["status"] = estado,
            ["detail"] = detalle
        };
        if (campo != null) problema["campo"] = campo;
        if (extra != null) problema["pista"] = extra;

        await contexto.Response.WriteAsync(JsonSerializer.Serialize(problema, JsonProblema));
    }
}

// ============================ Bitácora de auditoría ============================

/// <summary>
/// Mide la duración de cada petición y la escribe en la tabla Bitacora de la
/// base local. Va justo después del manejador de errores: llega aquí toda
/// petición, la autorizada o no, y ve el código HTTP final.
/// </summary>
public class RegistroBitacoraMiddleware(RequestDelegate siguiente, AlmacenLocal almacen, ILogger<RegistroBitacoraMiddleware> log)
{
    public async Task InvokeAsync(HttpContext contexto)
    {
        var reloj = System.Diagnostics.Stopwatch.StartNew();
        Exception error = null;
        try
        {
            await siguiente(contexto);
        }
        catch (Exception ex)
        {
            error = ex;
            throw;
        }
        finally
        {
            try
            {
                var nombreClave = contexto.Items.TryGetValue(ApiKeyMiddleware.ClaveNombre, out var valor)
                    ? Convert.ToString(valor)
                    : null;
                var estado = error is not null ? 500 : contexto.Response.StatusCode;

                if (!contexto.Request.Path.StartsWithSegments("/api/v1/salud"))
                {
                    almacen.RegistrarEnBitacora(
                        contexto.Connection.RemoteIpAddress?.ToString(),
                        string.IsNullOrWhiteSpace(nombreClave) ? "sin-clave" : nombreClave,
                        contexto.Request.Method,
                        contexto.Request.Path.ToString(),
                        estado,
                        reloj.ElapsedMilliseconds);
                }
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "No se pudo auditar la peticion.");
            }
        }
    }
}

// ============================== Filtro de IPs ==============================

/// <summary>
/// Filtro de red sencillo. Cuando Seguridad:PermitirRedLocal esta activado
/// (valor por defecto recomendado para red local), deja pasar cualquier IP
/// IPv4 de la LAN sin tener que configurar direcciones una por una.
/// La seguridad real la aporta el token X-Api-Key, no la direccion IP.
/// Si PermitirRedLocal esta desactivado, solo se aceptan las IPs de
/// Seguridad:IpsPermitidas (o localhost).
/// </summary>
public class FiltroIpsMiddleware
{
    private readonly RequestDelegate _siguiente;
    private readonly ILogger<FiltroIpsMiddleware> _log;
    private readonly bool _permitirTodas;
    private readonly bool _permitirRedLocal;
    private readonly HashSet<string> _permitidas = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>IP normalizada en texto: si es IPv4 mapeado a IPv6 se reduce a IPv4.</summary>
    private static string Normalizar(IPAddress recibida) =>
        recibida is null ? "" : (recibida.IsIPv4MappedToIPv6 ? recibida.MapToIPv4() : recibida).ToString();

    public FiltroIpsMiddleware(RequestDelegate siguiente, IOptionsMonitor<OpcionesSeguridad> opciones,
        ILogger<FiltroIpsMiddleware> log)
    {
        _siguiente = siguiente;
        _log = log;

        var seguridad = opciones.CurrentValue;
        _permitirRedLocal = seguridad.PermitirRedLocal;

        foreach (var texto in seguridad.IpsPermitidas ?? [])
        {
            var limpia = texto.Trim();
            if (limpia == "*") { _permitirTodas = true; continue; }
            if (IPAddress.TryParse(limpia, out var ip))
                _permitidas.Add(Normalizar(ip));
        }

        _log.LogInformation(
            "Filtro de red: permitirRedLocal={PermitirRedLocal}; IPs configuradas={IPs}",
            _permitirRedLocal, string.Join(", ", _permitidas));
    }

    public async Task InvokeAsync(HttpContext contexto)
    {
        if (_permitirTodas)
        {
            await _siguiente(contexto);
            return;
        }

        var ip = Normalizar(contexto.Connection.RemoteIpAddress);

        // Siempre permitir localhost (misma maquina)
        if (ip == "127.0.0.1" || ip == "::1")
        {
            await _siguiente(contexto);
            return;
        }

        // Si la red local esta habilitada, aceptar cualquier IPv4 de la LAN
        if (_permitirRedLocal && IPAddress.TryParse(ip, out var ipCliente) &&
            ipCliente.AddressFamily == AddressFamily.InterNetwork &&
            !IPAddress.IsLoopback(ipCliente))
        {
            await _siguiente(contexto);
            return;
        }

        // Si hay IPs configuradas explicitamente, verificar contra ellas
        if (_permitidas.Contains(ip))
        {
            await _siguiente(contexto);
            return;
        }

        _log.LogWarning("Peticion rechazada desde {Ip} a {Ruta}: IP no autorizada.",
            ip, contexto.Request.Path);
        contexto.Response.StatusCode = 403;
        contexto.Response.ContentType = "application/problem+json";
        await contexto.Response.WriteAsync(
            "{\"type\":\"about:blank\",\"title\":\"Fuera de rango\",\"status\":403," +
            "\"detail\":\"Esta API solo acepta peticiones de la red local autorizada.\"}");
    }
}

// ============================== API Key middleware ==============================

/// <summary>
/// Exige la cabecera X-Api-Key en todo lo que no sea publico. Acepta la clave
/// maestra (Seguridad:ApiKey) o una clave externa activa de la base local,
/// respetando su alcance: las de lectura solo pueden hacer GET, las de
/// escritura todo lo demas. Las claves externas se comparan por su hash SHA-256,
/// y la maestra en tiempo constante para no filtrarla por tiempos de respuesta.
/// El resultado queda en HttpContext.Items: "EsMaestra" y "NombreClave".
/// </summary>
public class ApiKeyMiddleware(
    RequestDelegate siguiente,
    ILogger<ApiKeyMiddleware> log,
    ProveedoraClaveMaestra maestra,
    AlmacenLocal almacen)
{
    public const string NombreCabecera = "X-Api-Key";
    public const string ClaveEsMaestra = "EsMaestra";
    public const string ClaveNombre = "NombreClave";

    private static readonly string[] RutasPublicas = ["/api/v1/salud"];

    /// <summary>True cuando la peticion vino con la clave maestra.</summary>
    public static bool VinoConMaestra(HttpContext contexto) =>
        contexto.Items.TryGetValue(ClaveEsMaestra, out var valor) && valor is true;

    public async Task InvokeAsync(HttpContext contexto)
    {
        if (EsPublica(contexto.Request.Path))
        {
            await siguiente(contexto);
            return;
        }

        var recibida = contexto.Request.Headers[NombreCabecera].ToString();

        if (EsMaestra(recibida))
        {
            contexto.Items[ClaveEsMaestra] = true;
            contexto.Items[ClaveNombre] = "maestra";
            await siguiente(contexto);
            return;
        }

        var externa = almacen.BuscarClaveExterna(recibida);

        if (externa != null && AlcancePermite(externa, contexto.Request.Method))
        {
            contexto.Items[ClaveEsMaestra] = false;
            contexto.Items[ClaveNombre] = externa.Nombre;
            almacen.MarcarUsoClave(externa.Id);
            await siguiente(contexto);
            return;
        }

        if (externa != null)
        {
            log.LogWarning("Clave externa {Nombre} sin alcance para {Metodo} {Ruta}.",
                externa.Nombre, contexto.Request.Method, contexto.Request.Path);
            contexto.Response.StatusCode = 403;
            contexto.Response.ContentType = "application/problem+json";
            await contexto.Response.WriteAsync(
                "{\"type\":\"about:blank\",\"title\":\"Sin permiso\",\"status\":403," +
                "\"detail\":\"Esta clave externa no tiene alcance para esta operacion.\"}");
            return;
        }

        log.LogWarning("Peticion sin API Key valida a {Ruta} desde {Ip}.",
            contexto.Request.Path, contexto.Connection.RemoteIpAddress);
        contexto.Response.StatusCode = 401;
        contexto.Response.ContentType = "application/problem+json";
        await contexto.Response.WriteAsync(
            "{\"type\":\"about:blank\",\"title\":\"No autorizado\",\"status\":401," +
            "\"detail\":\"Falta la cabecera X-Api-Key o su valor no es correcto.\"}");
    }

    private static bool AlcancePermite(AlmacenLocal.RegistroClave clave, string metodo) =>
        metodo is "GET" or "HEAD" or "OPTIONS"
            ? clave.PermiteLectura
            : clave.PermiteEscritura;

    private bool EsMaestra(string recibida)
    {
        if (string.IsNullOrEmpty(recibida)) return false;
        var esperada = Encoding.UTF8.GetBytes(maestra.Clave ?? "");
        if (esperada.Length == 0) return false;

        var bytes = Encoding.UTF8.GetBytes(recibida);
        if (bytes.Length != esperada.Length) return false;

        return CryptographicOperations.FixedTimeEquals(bytes, esperada);
    }

    private static bool EsPublica(string ruta)
    {
        if (string.IsNullOrEmpty(ruta) || ruta == "/") return true;
        foreach (var publica in RutasPublicas)
            if (ruta.StartsWith(publica, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

// ========================== Limitador de tasa ==========================

/// <summary>Una ventana fija por minuto para cada IP de cliente.</summary>
public static class LimitadorPorIp
{
    public const string Politica = "por-ip";

    public static RateLimitPartition<string> Particionar(HttpContext contexto) =>
        RateLimitPartition.GetFixedWindowLimiter(
            contexto.Connection.RemoteIpAddress?.ToString() ?? "desconocida",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = contexto.RequestServices
                    .GetRequiredService<IOptions<OpcionesSeguridad>>().Value.PeticionesPorMinuto,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
}
