#nullable enable
#pragma warning disable CS8618 // Las propiedades nulas del dominio se completan al mapear
namespace ApiBioStarPura;

// ------------------------------- Excepciones -------------------------------

/// <summary>El dato que llego por la API (o su combinacion) no tiene sentido.</summary>
public class ExcepcionValidacion : Exception
{
    public string? Campo { get; }

    public ExcepcionValidacion(string mensaje) : base(mensaje) { }
    public ExcepcionValidacion(string campo, string mensaje) : base(mensaje) { Campo = campo; }
}

/// <summary>Lo pedido no existe (persona, dispositivo, clave...).</summary>
public class ExcepcionNoEncontrado : Exception
{
    public ExcepcionNoEncontrado(string mensaje) : base(mensaje) { }
}

/// <summary>Fallo la comunicacion o la respuesta de BioStar.</summary>
public class ExcepcionBioStar : Exception
{
    public string? CodigoBioStar { get; }
    public int CodigoHttp { get; }

    public ExcepcionBioStar(string mensaje) : base(mensaje) { }
    public ExcepcionBioStar(string mensaje, Exception causa) : base(mensaje, causa) { }
    public ExcepcionBioStar(string mensaje, string? codigoBioStar, int codigoHttp)
        : base(mensaje) { CodigoBioStar = codigoBioStar; CodigoHttp = codigoHttp; }
}

// --------------------------------- Modelos ---------------------------------

/// <summary>Relacion por id (y nombre si BioStar lo trae).</summary>
public record ReferenciaNombrada(string? Id, string? Nombre);

public enum TipoEvento
{
    Desconocido,
    AutenticacionExitosa,
    AutenticacionFallida,
    AccesoDenegado,
    Puerta,
    Sistema
}

public enum RolMarcacion
{
    SinMarca,
    Entrada,
    Salida,
    Intermedia
}

/// <summary>Persona registrada en el biometrico.</summary>
public class Persona
{
    public string Id { get; set; } = "";
    public string Nombre { get; set; } = "";
    public string Email { get; set; }
    public string Telefono { get; set; }
    public bool Deshabilitado { get; set; }
    public string FotoBase64 { get; set; }
    public bool TieneRostroEnrolado { get; set; }
    public string GrupoUsuarioId { get; set; }
    public string GrupoUsuarioNombre { get; set; }
    public DateTime? FechaInicio { get; set; }
    public DateTime? FechaExpiracion { get; set; }
    public List<ReferenciaNombrada> GruposAcceso { get; } = new();
}

/// <summary>Rostro detectado por BioStar al analizar una foto.</summary>
public class RostroDetectado
{
    /// <summary>Recorte normalizado del rostro, base64.</summary>
    public string ImagenNormalizada { get; set; } = "";
    public string Plantilla { get; set; }
    public string PlantillaSecundaria { get; set; }

    public bool TienePlantillas =>
        !string.IsNullOrWhiteSpace(Plantilla) || !string.IsNullOrWhiteSpace(PlantillaSecundaria);
}

/// <summary>Terminal biometrico.</summary>
public class Dispositivo
{
    public string Id { get; set; } = "";
    public string Nombre { get; set; } = "";
    public string TipoId { get; set; }
    public string TipoNombre { get; set; }
    public string Estado { get; set; }
    public bool SoportaRostroDesdeImagen { get; set; }
}

/// <summary>Turno semanal que se materializa en BioStar (Schedule).</summary>
public class Horario
{
    public string Nombre { get; set; } = "";
    public TimeSpan HoraEntrada { get; set; }
    public TimeSpan HoraSalida { get; set; }
    public List<DayOfWeek> Dias { get; } = new();

    public bool CruzaMedianoche => HoraSalida <= HoraEntrada;
    public TimeSpan Duracion => CruzaMedianoche
        ? (TimeSpan.FromDays(1) - HoraEntrada) + HoraSalida
        : HoraSalida - HoraEntrada;
}

/// <summary>Lo que salio de materializar los horarios del alta.</summary>
public class ResultadoHorario
{
    public List<ReferenciaNombrada> Horarios { get; } = new();
    public List<ReferenciaNombrada> GruposAcceso { get; } = new();
    public ReferenciaNombrada Horario { get; set; }
    public ReferenciaNombrada GrupoAcceso { get; set; }
    public List<string> Avisos { get; } = new();
    public string NombresUnidos => string.Join(", ", Horarios.Where(h => h.Nombre != null).Select(h => h.Nombre));
}

/// <summary>Marcacion registrada por un terminal.</summary>
public class Evento
{
    public string Id { get; set; }
    public DateTime FechaHora { get; set; }
    public DateTime? FechaHoraServidor { get; set; }
    public string UsuarioId { get; set; }
    public string UsuarioNombre { get; set; }
    public string DispositivoId { get; set; }
    public string DispositivoNombre { get; set; }
    public string CodigoEvento { get; set; }
    public string NombreEvento { get; set; }
    public TipoEvento Tipo { get; set; }
    public RolMarcacion Rol { get; set; }
    public int? TeclaTna { get; set; }
    public string Descripcion { get; set; }

    /// <summary>Iluminacion o imagen del terminal: cuenta como posible marcacion.</summary>
    public bool EsMarcacionValida => Tipo is TipoEvento.AutenticacionExitosa or TipoEvento.Puerta or TipoEvento.Sistema
                                     || (Tipo == TipoEvento.Desconocido && !string.IsNullOrEmpty(NombreEvento));
}

/// <summary>Resultado paginado generico.</summary>
public sealed class Pagina<T>(List<T> elementos, int total, int desplazamiento, int limite)
{
    public IReadOnlyList<T> Elementos { get; } = elementos;
    public int Total { get; } = total;
    public int Desplazamiento { get; } = desplazamiento;
    public int Limite { get; } = limite;
}
#pragma warning restore CS8618
