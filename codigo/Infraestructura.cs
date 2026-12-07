using System.Globalization;
using System.Text.Json;

namespace ApiBioStarPura;

/// <summary>
/// Conversiones de hora entre la zona de BioStar y UTC. BioStar etiqueta sus
/// fechas con "Z" pero las expresa en la hora de su consola, asi que aqui
/// se decide si hay que convertirlas o dejarlas tal cual.
/// </summary>
public static class ZonaHorariaHelper
{
    /// <summary>Equivalencias Windows &lt;-&gt; IANA utiles en Mexico.</summary>
    private static readonly IReadOnlyDictionary<string, string> Equivalencias =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            ["Central America Standard Time"] = "America/Guatemala",
            ["America/Guatemala"] = "Central America Standard Time",
            ["Central Standard Time (Mexico)"] = "America/Mexico_City",
            ["Mountain Standard Time (Mexico)"] = "America/Chihuahua",
            ["Pacific Standard Time (Mexico)"] = "America/Tijuana",
            ["US Eastern Standard Time"] = "America/Cancun",
            ["America/Mexico_City"] = "Central Standard Time (Mexico)",
            ["America/Chihuahua"] = "Mountain Standard Time (Mexico)",
            ["America/Tijuana"] = "Pacific Standard Time (Mexico)",
            ["America/Cancun"] = "US Eastern Standard Time"
        };

    /// <summary>Resuelve la zona por id (Windows o IANA); nunca lanza: cae en la local.</summary>
    public static TimeZoneInfo Resolver(string zonaId)
    {
        if (!string.IsNullOrWhiteSpace(zonaId))
        {
            var directa = Probar(zonaId.Trim());
            if (directa != null) return directa;

            if (Equivalencias.TryGetValue(zonaId.Trim(), out var equivalente))
            {
                var traducida = Probar(equivalente);
                if (traducida != null) return traducida;
            }
        }
        return TimeZoneInfo.Local;
    }

    private static TimeZoneInfo Probar(string zonaId)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(zonaId); }
        catch (TimeZoneNotFoundException) { return null; }
        catch (InvalidTimeZoneException) { return null; }
    }

    public static DateTime HoyEnZona(TimeZoneInfo zona) =>
        TimeZoneInfo.ConvertTime(DateTime.Now, zona).Date;

    /// <summary>Instante actual expresado en la zona, sin informacion de zona.</summary>
    public static DateTime AhoraEnZona(TimeZoneInfo zona) =>
        DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(DateTime.Now, zona), DateTimeKind.Unspecified);

    /// <summary>Interpreta la fecha como hora de la zona y la lleva a UTC.</summary>
    public static DateTime LocalAZonaUtc(DateTime fecha, TimeZoneInfo zona) =>
        DateTime.SpecifyKind(
            TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(fecha, DateTimeKind.Unspecified), zona),
            DateTimeKind.Utc);

    /// <summary>Convierte un instante UTC a la hora que muestra la consola BioStar.</summary>
    public static DateTime UtcAZonaLocal(DateTime fechaUtc, TimeZoneInfo zona) =>
        DateTime.SpecifyKind(
            TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(fechaUtc, DateTimeKind.Utc), zona),
            DateTimeKind.Unspecified);

    public static string DescribirDesfase(TimeZoneInfo zona, DateTime? referencia = null)
    {
        var instante = referencia ?? DateTime.Now;
        var desfase = zona.GetUtcOffset(instante);
        return "UTC" + (desfase >= TimeSpan.Zero ? "+" : "-") +
               Math.Abs(desfase.Hours).ToString("00", CultureInfo.InvariantCulture) + ":" +
               Math.Abs(desfase.Minutes).ToString("00", CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// Serializa a texto y envuelve en StringContent con Content-Length definido.
/// BioStar 2 no admite cuerpos chunked: si la peticion parte sin
/// Content-Length responde "Failed to login for invalid username or password".
/// </summary>
public static class ContenidoJson
{
    private static readonly JsonSerializerOptions Opciones = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static StringContent Crear(object cuerpo)
    {
        var texto = JsonSerializer.Serialize(cuerpo, cuerpo.GetType(), Opciones);
        return new StringContent(texto, System.Text.Encoding.UTF8, "application/json");
    }
}

/// <summary>
/// Lectura tolerante del JSON de BioStar: numeros como cadenas, booleanos como
/// "true"/"false", relaciones a veces objeto y otras veces valor plano, fechas
/// epoch o ISO. Todo ese desorden se absorbe aqui.
/// </summary>
public static class Mapeadores
{
    public static string Texto(JsonElement nodo, string nombre)
    {
        if (!nodo.TryGetProperty(nombre, out var valor)) return null;
        return valor.ValueKind switch
        {
            JsonValueKind.String => valor.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => valor.ToString(),
            _ => null
        };
    }

    public static bool Booleano(JsonElement nodo, string nombre)
    {
        if (!nodo.TryGetProperty(nombre, out var valor)) return false;
        switch (valor.ValueKind)
        {
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            case JsonValueKind.Number: return valor.GetInt64() != 0;
            case JsonValueKind.String:
                var s = valor.GetString();
                return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1";
            default: return false;
        }
    }

    public static int Entero(JsonElement nodo, string nombre)
    {
        if (!nodo.TryGetProperty(nombre, out var valor)) return 0;
        switch (valor.ValueKind)
        {
            case JsonValueKind.Number: return valor.GetInt32();
            case JsonValueKind.String:
                return int.TryParse(valor.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
            default: return 0;
        }
    }

    /// <summary>Lee una relacion {id, name}; si viene plana la toma como id.</summary>
    public static ReferenciaNombrada Referencia(JsonElement nodo, string nombre)
    {
        if (!nodo.TryGetProperty(nombre, out var valor)) return null;
        switch (valor.ValueKind)
        {
            case JsonValueKind.Object:
                var id = Texto(valor, "id");
                var etiqueta = Texto(valor, "name");
                if (id == null && etiqueta == null) return null;
                return new ReferenciaNombrada(id, etiqueta);
            case JsonValueKind.String or JsonValueKind.Number:
                return new ReferenciaNombrada(valor.ToString(), null);
            default:
                return null;
        }
    }

    /// <summary>Fecha BioStar: epoch en milisegundos (numero o texto) o ISO con Z.</summary>
    /// <remarks>
    /// El "Z" del campo datetime de eventos NO es UTC real: ya llega en la hora
    /// de consola. Se devuelve Unspecified sin reconvertir.
    /// </remarks>
    public static DateTime? Fecha(JsonElement nodo, string nombre)
    {
        if (!nodo.TryGetProperty(nombre, out var valor)) return null;

        switch (valor.ValueKind)
        {
            case JsonValueKind.Number:
                return DesdeEpoch(valor.GetInt64());
            case JsonValueKind.String:
                var s = valor.GetString();
                if (string.IsNullOrWhiteSpace(s)) return null;

                if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var epoch))
                    return DesdeEpoch(epoch);

                if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var iso))
                    return DateTime.SpecifyKind(iso, DateTimeKind.Unspecified);

                return null;
            default:
                return null;
        }
    }

    private static DateTime? DesdeEpoch(long milisegundos)
    {
        if (milisegundos <= 0) return null;
        try
        {
            return DateTime.SpecifyKind(
                DateTimeOffset.FromUnixTimeMilliseconds(milisegundos).UtcDateTime,
                DateTimeKind.Unspecified);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Devuelve la coleccion "rows" pedida, o vacia.</summary>
    public static List<JsonElement> Filas(JsonElement raiz, string nombreColeccion)
    {
        var resultado = new List<JsonElement>();
        if (!raiz.TryGetProperty(nombreColeccion, out var coleccion) ||
            coleccion.ValueKind != JsonValueKind.Object) return resultado;

        if (!coleccion.TryGetProperty("rows", out var filas) || filas.ValueKind != JsonValueKind.Array)
            return resultado;

        foreach (var fila in filas.EnumerateArray())
            resultado.Add(fila.Clone());
        return resultado;
    }

    public static int Total(JsonElement raiz, string nombreColeccion)
    {
        if (!raiz.TryGetProperty(nombreColeccion, out var coleccion) ||
            coleccion.ValueKind != JsonValueKind.Object) return 0;
        return Entero(coleccion, "total");
    }

    /// <summary>Clasifica el evento por el nombre del catalogo, no por codigo numerico.</summary>
    public static TipoEvento ClasificarEvento(string nombreEvento)
    {
        if (string.IsNullOrWhiteSpace(nombreEvento)) return TipoEvento.Desconocido;

        var n = nombreEvento.ToUpperInvariant();

        if (n.Contains("ACCESS_DENIED") || n.Contains("BLACKLIST") || n.Contains("SCHEDULE_LOCKED"))
            return TipoEvento.AccesoDenegado;

        if (n.StartsWith("VERIFY_SUCCESS", StringComparison.Ordinal) ||
            n.StartsWith("IDENTIFY_SUCCESS", StringComparison.Ordinal) ||
            n.StartsWith("DUAL_AUTH_SUCCESS", StringComparison.Ordinal))
            return TipoEvento.AutenticacionExitosa;

        if (n.StartsWith("VERIFY_FAIL", StringComparison.Ordinal) ||
            n.StartsWith("IDENTIFY_FAIL", StringComparison.Ordinal) ||
            n.StartsWith("AUTH_FAIL", StringComparison.Ordinal))
            return TipoEvento.AutenticacionFallida;

        if (n.Contains("DOOR") || n.Contains("UNLOCK") || n.Contains("LOCK") ||
            n.Contains("EXIT_BUTTON") || n.Contains("FORCED") || n.Contains("HELD"))
            return TipoEvento.Puerta;

        return TipoEvento.Sistema;
    }
}

/// <summary>Comprueba la foto antes de gastar una llamada a BioStar.</summary>
public static class ValidadorFoto
{
    public const int TamanoMaximoBytes = 4 * 1024 * 1024;
    public const int TamanoMinimoBytes = 1024;

    private static readonly char[] Separadores = [';', '"', '\r', '\n'];

    public static string Normalizar(string fotoBase64)
    {
        if (string.IsNullOrWhiteSpace(fotoBase64))
            throw new ExcepcionValidacion("fotoBase64", "La foto es obligatoria.");

        var limpio = fotoBase64.Trim();
        // Quita data:image/jpeg;base64, si viene con prefijo.
        var coma = limpio.IndexOf(',');
        if (coma > 0 && limpio.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) &&
            limpio.Substring(5, 10).Contains("base64"))
            limpio = limpio[(coma + 1)..];

        limpio = System.Text.RegularExpressions.Regex.Replace(limpio, @"\s", "");

        byte[] bytes;
        try { bytes = Convert.FromBase64String(limpio); }
        catch (FormatException)
        {
            throw new ExcepcionValidacion("fotoBase64",
                "La foto no es un base64 valido. Enviala como data:image/jpeg;base64,... o como base64 puro.");
        }

        if (bytes.Length < TamanoMinimoBytes)
            throw new ExcepcionValidacion("fotoBase64",
                "La foto es demasiado pequena para generar biometria facial. Usa una imagen de al menos 1 KB.");

        if (bytes.Length > TamanoMaximoBytes)
            throw new ExcepcionValidacion("fotoBase64",
                $"La foto pesa {Math.Round(bytes.Length / 1024.0 / 1024.0, 2)} MB y el maximo son 4 MB.");

        if (!EsImagen(bytes))
            throw new ExcepcionValidacion("fotoBase64",
                "El archivo no parece una imagen JPEG, PNG o BMP.");

        return limpio;
    }

    private static bool EsImagen(byte[] b)
    {
        if (b.Length < 4) return false;
        // JPEG FF D8 FF | PNG 89 50 4E 47 | BMP 42 4D
        return (b[0], b[1], b[2]) is (0xFF, 0xD8, 0xFF)
            || (b[0], b[1], b[2], b[3]) is (0x89, 0x50, 0x4E, 0x47)
            || (b[0], b[1]) is (0x42, 0x4D);
    }

    public static string EscaparCsv(string valor)
    {
        if (string.IsNullOrEmpty(valor)) return "";
        if (valor.IndexOfAny(Separadores) < 0) return valor;
        return "\"" + valor.Replace("\"", "\"\"") + "\"";
    }
}

