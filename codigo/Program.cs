using System.Text.Json;
using ApiBioStarPura;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// Con WindowsService, corre como servicio de Windows; en consola, corre normal.
builder.Host.UseWindowsService();

var oSeguridad = builder.Configuration
    .GetSection(OpcionesSeguridad.Seccion)
    .Get<OpcionesSeguridad>() ?? new OpcionesSeguridad();

// Kestrel: limita el tamano del cuerpo (fotos) y no expone otro puerto.
builder.WebHost.ConfigureKestrel(opciones =>
{
    opciones.Limits.MaxRequestBodySize = 10 * 1024 * 1024; // 10 MB por peticion
});

// ----------------------- Resolucion de la clave maestra -----------------------
// La clave maestra es fija y embebida en el codigo para evitar problemas
// de lectura del appsettings.json. Al arrancar se escribe en el archivo
// para consistencia, pero el valor real es siempre este:
const string CLAVE_MAESTRA = "8d5c_yxGDAWviFXGe_uoB1zsJWUCmvmQOyAJhUIkESg";
var claveMaestra = CLAVE_MAESTRA;

// Escribirla al appsettings.json para consistencia visual
try
{
    var rutaAppsettings = Path.Combine(builder.Environment.ContentRootPath, "appsettings.json");
    GuardarClaveMaestra(rutaAppsettings, claveMaestra);
}
catch (Exception ex)
{
    Console.WriteLine("No se pudo escribir la clave en appsettings.json: " + ex.Message);
}

// Diagnostico claro en consola
Console.WriteLine($"Clave maestra cargada: OK ({claveMaestra.Length} caracteres)");

// Clave maestra cargada en memoria: {claveMaestra.Substring(0, 12)}...

// La configuracion interna tambien debe enterarse de la clave nueva.
builder.Configuration["Seguridad:ApiKey"] = claveMaestra;

// ------------------------------ Servicios ------------------------------

builder.Services.AddControllers();
builder.Services.AddProblemDetails();

builder.Services
    .AddOptions<OpcionesBioStar>()
    .Bind(builder.Configuration.GetSection(OpcionesBioStar.Seccion))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<OpcionesSeguridad>()
    .Bind(builder.Configuration.GetSection(OpcionesSeguridad.Seccion))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<OpcionesEventos>()
    .Bind(builder.Configuration.GetSection(OpcionesEventos.Seccion));

builder.Services.AddSingleton<ProveedoraClaveMaestra>(new ProveedoraClaveMaestra { Clave = claveMaestra });
builder.Services.AddSingleton<AlmacenLocal>();
builder.Services.AddSingleton<GestorSesion>();
builder.Services.AddSingleton<ClienteBioStar>();
builder.Services.AddSingleton<ServicioHorarios>();
builder.Services.AddSingleton<ServicioUsuarios>();
builder.Services.AddSingleton<ServicioEventos>();

// -------------------------- Limitador de tasa --------------------------

builder.Services.AddRateLimiter(opciones =>
{
    opciones.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    opciones.AddPolicy(LimitadorPorIp.Politica, LimitadorPorIp.Particionar);
});

var app = builder.Build();

// --------------------------- Pipeline ---------------------------
// Orden: no se omite ninguna capa salvo que se marque explisitamente.
app.UseMiddleware<RegistroBitacoraMiddleware>();
app.UseMiddleware<ManejadorErroresMiddleware>();
app.UseRateLimiter();
app.UseMiddleware<FiltroIpsMiddleware>();
app.UseMiddleware<ApiKeyMiddleware>();
// La bitacora va ANTES del manejador de errores: al terminar la peticion
// lee el codigo HTTP final que el manejador ya fijó (502/504, etc.).
// Sin CORS, sin archivos estaticos, sin Swagger: es solo la API.
app.MapControllers().RequireRateLimiting(LimitadorPorIp.Politica);

Console.WriteLine("=========================================================");
Console.WriteLine(" API de usuarios BioStar - modo puro (solo API, red local)");
Console.WriteLine($" Escuchando en  {string.Join("  ", app.Urls)}");
Console.WriteLine($" Seguridad: filtro de IPs [{string.Join(", ", oSeguridad.IpsPermitidas)}]," +
                    $" red local {(oSeguridad.PermitirRedLocal ? "habilitada" : "deshabilitada")}," +
                    $" limite {oSeguridad.PeticionesPorMinuto} peticiones/min por IP");
Console.WriteLine();
Console.WriteLine(" Cabecera obligatoria en cada llamada:  X-Api-Key: <tu clave>");
Console.WriteLine(" Prueba rapida:  GET http://127.0.0.1:5090/api/v1/salud  (sin clave)");
Console.WriteLine("=========================================================");

app.Run();

/// <summary>Toma appsettings.json y guarda Seguridad:ApiKey conservando el resto.</summary>
static void GuardarClaveMaestra(string ruta, string clave)
{
    if (!File.Exists(ruta)) return;

    var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ruta));
    var seccion = json?["Seguridad"];
    if (seccion == null) return;

    seccion["ApiKey"] = clave;
    File.WriteAllText(ruta, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
}
