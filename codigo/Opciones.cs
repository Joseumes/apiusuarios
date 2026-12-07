using System.ComponentModel.DataAnnotations;

namespace ApiBioStarPura;

/// <summary>Conexion con el servidor BioStar 2 (seccion "BioStar" del appsettings).</summary>
public class OpcionesBioStar
{
    public const string Seccion = "BioStar";

    [Required(ErrorMessage = "BioStar:UrlBase es obligatorio, por ejemplo https://172.17.0.100")]
    public string UrlBase { get; set; } = "";

    [Required(ErrorMessage = "BioStar:Usuario es obligatorio.")]
    public string Usuario { get; set; } = "";

    [Required(ErrorMessage = "BioStar:Password es obligatorio.")]
    public string Password { get; set; } = "";

    /// <summary>Acepta el certificado autofirmado del servidor BioStar.</summary>
    public bool AceptarCertificadoAutofirmado { get; set; } = true;

    /// <summary>Si se indica, solo se acepta el certificado con esta huella SHA-256 (anti MITM).</summary>
    public string HuellaCertificado { get; set; }

    [Range(5, 300, ErrorMessage = "BioStar:TimeoutSegundos debe estar entre 5 y 300.")]
    public int TimeoutSegundos { get; set; } = 60;

    /// <summary>Zona horaria donde vive BioStar, p. ej. "Mountain Standard Time (Mexico)".</summary>
    public string ZonaHoraria { get; set; } = "Mountain Standard Time (Mexico)";

    /// <summary>True cuando la hora que entrega BioStar es UTC real y hay que llevarla a ZonaHoraria.</summary>
    public bool ConvertirHoraUtc { get; set; }

    /// <summary>Auto = visualFaces y si el servidor no lo acepta, faces clasica.</summary>
    public string ModoEnrolamientoFacial { get; set; } = "Auto";

    public string GrupoUsuarioPorDefecto { get; set; } = "1";

    public DateTime ExpiracionPorDefecto { get; set; } = new(2037, 12, 31, 23, 59, 0);

    public string[] ModelosConVisualFace { get; set; } =
        ["BioStation 3", "FaceStation F2", "FaceStation 2 AWB", "BioStation 2a", "BioEntry W3"];

    /// <summary>Los terminales con camara a color usan visualFaces.</summary>
    public bool UsaFaceClasica => string.Equals(ModoEnrolamientoFacial, "Face", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Seguridad propia de esta API (seccion "Seguridad").</summary>
public class OpcionesSeguridad
{
    public const string Seccion = "Seguridad";

    /// <summary>Clave maestra; si llega vacia se genera una aleatoria en el primer arranque.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>IPs adicionales de clientes autorizados, además de la red local opcional.</summary>
    public string[] IpsPermitidas { get; set; } = Array.Empty<string>();

    /// <summary>Permite clientes de las subredes IPv4 activas de esta máquina.</summary>
    public bool PermitirRedLocal { get; set; }

    [Range(5, 10000)]
    public int PeticionesPorMinuto { get; set; } = 120;
}

/// <summary>Reglas para interpretar las marcaciones (seccion "Eventos").</summary>
public class OpcionesEventos
{
    public const string Seccion = "Eventos";

    /// <summary>True: solo cuenta ENTRADA/SALIDA cuando se pulso la tecla T&amp;A correspondiente.</summary>
    public bool ExigirTeclaTna { get; set; } = true;
}

// --------------------------- Envoltorios de API ---------------------------

public class PeticionFoto { public string FotoBase64 { get; set; } = ""; }

public class PeticionConfigBioStar
{
    public string UrlBase { get; set; }
    public string Usuario { get; set; }
    public string Password { get; set; }
    public string ZonaHoraria { get; set; }
    public bool? ConvertirHoraUtc { get; set; }
    public int? TimeoutSegundos { get; set; }
    public bool? AceptarCertificadoAutofirmado { get; set; }
    public string HuellaCertificado { get; set; }
}

public class VistaConfigBioStar
{
    public string UrlBase { get; set; }
    public string Usuario { get; set; }
    public bool TienePassword { get; set; }
    public string ZonaHoraria { get; set; }
    public string ZonaEfectiva { get; set; }
    public string Desfase { get; set; }
    public bool ConvertirHoraUtc { get; set; }
    public int TimeoutSegundos { get; set; }
    public bool AceptarCertificadoAutofirmado { get; set; }
    public string HuellaCertificado { get; set; }
    public string ModoEnrolamientoFacial { get; set; }
    public string GrupoUsuarioPorDefecto { get; set; }
    public bool? BiostarAccesible { get; set; }
}

public class PeticionCrearClave
{
    [Required(AllowEmptyStrings = false, ErrorMessage = "El nombre de la clave es obligatorio.")]
    public string Nombre { get; set; } = "";
    public bool PermiteLectura { get; set; } = true;
    public bool PermiteEscritura { get; set; }
}

public class RespuestaClave
{
    public int Id { get; set; }
    public string Nombre { get; set; }
    public string Clave { get; set; }
    public bool PermiteLectura { get; set; }
    public bool PermiteEscritura { get; set; }
    public string Creada { get; set; }
}

public class VistaClave
{
    public int Id { get; set; }
    public string Nombre { get; set; }
    public bool PermiteLectura { get; set; }
    public bool PermiteEscritura { get; set; }
    public bool Activa { get; set; }
    public string Creada { get; set; }
    public string UltimoUso { get; set; }
}

public class PeticionAltaPersona
{
    public string Id { get; set; }
    [Required(AllowEmptyStrings = false, ErrorMessage = "El nombre es obligatorio.")]
    public string Nombre { get; set; } = "";
    public string Email { get; set; }
    public string Telefono { get; set; }
    [Required(AllowEmptyStrings = false, ErrorMessage = "La foto es obligatoria.")]
    public string FotoBase64 { get; set; } = "";
    public string GrupoUsuarioId { get; set; }
    public bool Deshabilitado { get; set; }
    public DateTime? FechaInicio { get; set; }
    public DateTime? FechaExpiracion { get; set; }

    /// <summary>Horario de turno (opcional): si llegan ambos se crea el Schedule en BioStar.</summary>
    public string HoraEntrada { get; set; }
    public string HoraSalida { get; set; }
    /// <summary>Dias 1=lunes ... 7=domingo. Si se omite, lunes a viernes.</summary>
    public List<int> Dias { get; set; }
    public string SabadoEntrada { get; set; }
    public string SabadoSalida { get; set; }
}

public class PeticionActualizarPersona
{
    public string Nombre { get; set; }
    public string Email { get; set; }
    public string Telefono { get; set; }
    public string FotoBase64 { get; set; }
    public bool? Deshabilitado { get; set; }
    public DateTime? FechaExpiracion { get; set; }
    public string HoraEntrada { get; set; }
    public string HoraSalida { get; set; }
    public List<int> Dias { get; set; }
    public string SabadoEntrada { get; set; }
    public string SabadoSalida { get; set; }
}

public class RespuestaPersonaFicha
{
    public string Id { get; set; }
    public string Nombre { get; set; }
    public string Email { get; set; }
    public string Telefono { get; set; }
    public bool Deshabilitado { get; set; }
    public bool TieneRostroEnrolado { get; set; }
    public DateTime? FechaInicio { get; set; }
    public DateTime? FechaExpiracion { get; set; }
    public List<string> GruposAcceso { get; set; } = new();
}

public class RespuestaAltaPersona
{
    public string UsuarioId { get; set; }
    public string Nombre { get; set; }
    public bool RostroEnrolado { get; set; }
    public string HorarioNombre { get; set; }
    public string GrupoAccesoId { get; set; }
    public string GrupoAccesoNombre { get; set; }
    public List<string> Avisos { get; } = new();
}

public class RespuestaValidarFoto
{
    public bool RostroDetectado { get; set; }
    public string RostroBase64 { get; set; }
    public string Mensaje { get; set; }
}

// ----------------------------- Respuestas eventos -----------------------------

public class RespuestaEvento
{
    public DateTime FechaHora { get; set; }
    public DateTime? FechaHoraServidor { get; set; }
    public string UsuarioId { get; set; }
    public string UsuarioNombre { get; set; }
    public string Dispositivo { get; set; }
    public string Tipo { get; set; }
    public string Rol { get; set; }
    public string Evento { get; set; }
    public string Descripcion { get; set; }
    public string CodigoEvento { get; set; }
}

public class RespuestaResumenDia
{
    public string UsuarioId { get; set; }
    public string UsuarioNombre { get; set; }
    public string Fecha { get; set; }
    public int TotalEventos { get; set; }
    public int Marcaciones { get; set; }
    public int IntentosFallidos { get; set; }
    public string PrimeraEntrada { get; set; }
    public string UltimaSalida { get; set; }
    public double? HorasEnSitio { get; set; }
    public List<string> Avisos { get; } = new();
    public List<RespuestaEvento> Eventos { get; } = new();
}

public class RespuestaDiaResumen
{
    public string Fecha { get; set; }
    public int Marcaciones { get; set; }
    public string PrimeraEntrada { get; set; }
    public string UltimaSalida { get; set; }
    public double? HorasEnSitio { get; set; }
}

public class RespuestaResumenRango
{
    public string UsuarioId { get; set; }
    public string UsuarioNombre { get; set; }
    public string Desde { get; set; }
    public string Hasta { get; set; }
    public int TotalEventos { get; set; }
    public int Marcaciones { get; set; }
    public int IntentosFallidos { get; set; }
    public double? HorasTotales { get; set; }
    public List<string> Avisos { get; } = new();
    public List<RespuestaDiaResumen> Dias { get; } = new();
}

public class RespuestaUsuarioReporte
{
    public string UsuarioId { get; set; }
    public string UsuarioNombre { get; set; }
    public int DiasConMarca { get; set; }
    public int Marcaciones { get; set; }
    public int IntentosFallidos { get; set; }
    public string PrimeraMarca { get; set; }
    public string UltimaMarca { get; set; }
    public double? HorasTotales { get; set; }
}

public class RespuestaReporteGeneral
{
    public string Desde { get; set; }
    public string Hasta { get; set; }
    public int TotalPersonas { get; set; }
    public double? TotalHoras { get; set; }
    public List<string> Avisos { get; } = new();
    public List<RespuestaUsuarioReporte> Usuarios { get; } = new();
}
