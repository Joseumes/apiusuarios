using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace ApiBioStarPura;

/// <summary>
/// Almacen local (SQLite junto al ejecutable). Guarda solo dos cosas:
/// las claves externas (con hash, nunca el texto de la clave) y la bitacora
/// de auditoria de peticiones. No guarda datos de personas: eso vive en BioStar.
/// </summary>
public class AlmacenLocal
{
    private readonly string _cadena;
    private readonly ILogger<AlmacenLocal> _log;

    /// <summary>SQLite no permite escrituras concurrentes: todo pasa por este candado.</summary>
    private static readonly object Cerrojo = new();

    public AlmacenLocal(ILogger<AlmacenLocal> log)
    {
        _log = log;
        var ruta = Path.Combine(AppContext.BaseDirectory, "datos-locales.db");
        _cadena = new SqliteConnectionStringBuilder { DataSource = ruta, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
        CrearTablas();
    }

    private void CrearTablas()
    {
        lock (Cerrojo)
        {
            using var conexion = new SqliteConnection(_cadena);
            conexion.Open();

            using (var comando = conexion.CreateCommand())
            {
                comando.CommandText = """
                    CREATE TABLE IF NOT EXISTS ClavesExternas (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        Nombre TEXT NOT NULL,
                        ClaveHash TEXT NOT NULL UNIQUE,
                        PermiteLectura INTEGER NOT NULL DEFAULT 1,
                        PermiteEscritura INTEGER NOT NULL DEFAULT 0,
                        Activa INTEGER NOT NULL DEFAULT 1,
                        Creada TEXT NOT NULL,
                        UltimoUso TEXT NULL
                    );
                    CREATE TABLE IF NOT EXISTS Bitacora (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        Momento TEXT NOT NULL,
                        Ip TEXT,
                        Clave TEXT,
                        Metodo TEXT NOT NULL,
                        Ruta TEXT NOT NULL,
                        Estado INTEGER NOT NULL,
                        DuracionMs INTEGER NOT NULL
                    );
                    """;
                comando.ExecuteNonQuery();
            }

            // La bitacora no crece sin control: se recorta si pasa de 50 mil filas.
            using (var comando = conexion.CreateCommand())
            {
                comando.CommandText = """
                    SELECT COUNT(*) FROM Bitacora;
                    """;
                var filas = Convert.ToInt64(comando.ExecuteScalar());
                if (filas > 50_000)
                {
                    using var recorte = conexion.CreateCommand();
                    recorte.CommandText = "DELETE FROM Bitacora WHERE Id <= (SELECT Id FROM Bitacora ORDER BY Id DESC LIMIT 1 OFFSET 40000);";
                    recorte.ExecuteNonQuery();
                    _log.LogInformation("Bitacora recortada de {Filas} filas.", filas);
                }
            }
        }
    }

    // ------------------------------ Claves externas ------------------------------

    /// <summary>Registro de una clave externa. La clave en claro se muestra UNA vez.</summary>
    public sealed class RegistroClave
    {
        public int Id { get; init; }
        public string Nombre { get; init; }
        public string Hash { get; init; }
        public bool PermiteLectura { get; init; }
        public bool PermiteEscritura { get; init; }
        public string Creada { get; init; }
    }

    private static string HashDe(string clave)
    {
        var bytes = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(clave ?? ""));
        return Convert.ToHexString(bytes);
    }

    public RegistroClave CrearClaveExterna(string nombre, bool permiteLectura, bool permiteEscritura, out string claveEnClaro)
    {
        claveEnClaro = GeneradorClaves.CrearClave();
        var hash = HashDe(claveEnClaro);
        var creada = DateTime.Now.ToString("o");

        lock (Cerrojo)
        {
            using var conexion = new SqliteConnection(_cadena);
            conexion.Open();
            using var comando = conexion.CreateCommand();
            comando.CommandText = """
                INSERT INTO ClavesExternas (Nombre, ClaveHash, PermiteLectura, PermiteEscritura, Activa, Creada)
                VALUES ($n, $h, $l, $e, 1, $c);
                SELECT last_insert_rowid();
                """;
            comando.Parameters.AddWithValue("$n", nombre.Trim());
            comando.Parameters.AddWithValue("$h", hash);
            comando.Parameters.AddWithValue("$l", permiteLectura ? 1 : 0);
            comando.Parameters.AddWithValue("$e", permiteEscritura ? 1 : 0);
            comando.Parameters.AddWithValue("$c", creada);
            var id = Convert.ToInt32(comando.ExecuteScalar());

            return new RegistroClave
            {
                Id = id,
                Nombre = nombre.Trim(),
                Hash = hash,
                PermiteLectura = permiteLectura,
                PermiteEscritura = permiteEscritura,
                Creada = creada
            };
        }
    }

    /// <summary>Busca una clave externa por su hash. Devuelve null si no existe o esta desactivada.</summary>
    public RegistroClave BuscarClaveExterna(string claveRecibida)
    {
        if (string.IsNullOrEmpty(claveRecibida)) return null;

        var hash = HashDe(claveRecibida);

        lock (Cerrojo)
        {
            using var conexion = new SqliteConnection(_cadena);
            conexion.Open();
            using var comando = conexion.CreateCommand();
            comando.CommandText = """
                SELECT Id, Nombre, PermiteLectura, PermiteEscritura, Creada
                FROM ClavesExternas
                WHERE ClaveHash = $h AND Activa = 1
                """;
            comando.Parameters.AddWithValue("$h", hash);

            using var lector = comando.ExecuteReader();
            if (!lector.Read()) return null;

            return new RegistroClave
            {
                Id = lector.GetInt32(0),
                Nombre = lector.GetString(1),
                Hash = hash,
                PermiteLectura = lector.GetInt32(2) != 0,
                PermiteEscritura = lector.GetInt32(3) != 0,
                Creada = lector.GetString(4)
            };
        }
    }

    public void MarcarUsoClave(int id)
    {
        try
        {
            lock (Cerrojo)
            {
                using var conexion = new SqliteConnection(_cadena);
                conexion.Open();
                using var comando = conexion.CreateCommand();
                comando.CommandText = "UPDATE ClavesExternas SET UltimoUso = $u WHERE Id = $i";
                comando.Parameters.AddWithValue("$u", DateTime.Now.ToString("o"));
                comando.Parameters.AddWithValue("$i", id);
                comando.ExecuteNonQuery();
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "No se pudo marcar el ultimo uso de la clave {Id}.", id);
        }
    }

    public List<VistaClave> ListarClavesExternas()
    {
        var lista = new List<VistaClave>();
        lock (Cerrojo)
        {
            using var conexion = new SqliteConnection(_cadena);
            conexion.Open();
            using var comando = conexion.CreateCommand();
            comando.CommandText = """
                SELECT Id, Nombre, PermiteLectura, PermiteEscritura, Activa, Creada, UltimoUso
                FROM ClavesExternas ORDER BY Id
                """;
            using var lector = comando.ExecuteReader();
            while (lector.Read())
            {
                var ultimo = lector.IsDBNull(6) ? null : lector.GetString(6);
                lista.Add(new VistaClave
                {
                    Id = lector.GetInt32(0),
                    Nombre = lector.GetString(1),
                    PermiteLectura = lector.GetInt32(2) != 0,
                    PermiteEscritura = lector.GetInt32(3) != 0,
                    Activa = lector.GetInt32(4) != 0,
                    Creada = lector.GetString(5),
                    UltimoUso = ultimo
                });
            }
        }
        return lista;
    }

    public bool EliminarClaveExterna(int id)
    {
        lock (Cerrojo)
        {
            using var conexion = new SqliteConnection(_cadena);
            conexion.Open();
            using var comando = conexion.CreateCommand();
            comando.CommandText = "DELETE FROM ClavesExternas WHERE Id = $i";
            comando.Parameters.AddWithValue("$i", id);
            return comando.ExecuteNonQuery() > 0;
        }
    }

    // -------------------------------- Bitacora --------------------------------

    public void RegistrarEnBitacora(string ip, string nombreClave, string metodo, string ruta, int estado, long duracionMs)
    {
        try
        {
            lock (Cerrojo)
            {
                using var conexion = new SqliteConnection(_cadena);
                conexion.Open();
                using var comando = conexion.CreateCommand();
                comando.CommandText = """
                    INSERT INTO Bitacora (Momento, Ip, Clave, Metodo, Ruta, Estado, DuracionMs)
                    VALUES ($m, $ip, $c, $me, $r, $e, $d)
                    """;
                comando.Parameters.AddWithValue("$m", DateTime.Now.ToString("o"));
                comando.Parameters.AddWithValue("$ip", ip ?? "");
                comando.Parameters.AddWithValue("$c", nombreClave ?? "sin-clave");
                comando.Parameters.AddWithValue("$me", metodo);
                comando.Parameters.AddWithValue("$r", ruta);
                comando.Parameters.AddWithValue("$e", estado);
                comando.Parameters.AddWithValue("$d", duracionMs);
                comando.ExecuteNonQuery();
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "No se pudo escribir en la bitacora de auditoria.");
        }
    }
}

/// <summary>Claves criptograficamente aleatorias para API keys.</summary>
public static class GeneradorClaves
{
    /// <summary>Clave de 32 bytes aleatorios, en base64 sin simbolos problematicos.</summary>
    public static string CrearClave()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace("+", "-").Replace("/", "_");
    }
}
