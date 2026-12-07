using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ApiBioStarPura;

// =============================== Validadores ===============================

/// <summary>Convierte las horas y dias del alta en Horarios validos y con nombre estable.</summary>
public static class ValidadorHorario
{
    private static readonly TimeSpan DuracionMinima = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan DuracionMaxima = TimeSpan.FromHours(16);

    public static Horario Construir(string horaEntrada, string horaSalida, IEnumerable<int> dias)
    {
        var entrada = ParsearHora(horaEntrada, "horaEntrada");
        var salida = ParsearHora(horaSalida, "horaSalida");

        var horario = new Horario { HoraEntrada = entrada, HoraSalida = salida };
        horario.Dias.AddRange(ParsearDias(dias));

        if (entrada == salida)
            throw new ExcepcionValidacion("horaSalida", "La hora de salida no puede ser igual a la de entrada.");

        if (horario.Duracion < DuracionMinima)
            throw new ExcepcionValidacion("horaSalida",
                $"El turno dura {(int)horario.Duracion.TotalMinutes} minutos; el minimo son 30.");

        if (horario.Duracion > DuracionMaxima)
            throw new ExcepcionValidacion("horaSalida",
                $"El turno dura {Math.Round(horario.Duracion.TotalHours, 1)} horas; el maximo son 16.");

        horario.Nombre = GenerarNombre(horario);
        return horario;
    }

    /// <summary>General y, si se indica, uno propio para el sabado.</summary>
    public static List<Horario> ConstruirMultiples(string horaEntrada, string horaSalida,
        List<int> dias, string sabadoEntrada, string sabadoSalida)
    {
        var general = Construir(horaEntrada, horaSalida, dias);

        var sinSabadoE = string.IsNullOrWhiteSpace(sabadoEntrada);
        var sinSabadoS = string.IsNullOrWhiteSpace(sabadoSalida);
        if (sinSabadoE && sinSabadoS) return [general];

        if (sinSabadoE || sinSabadoS)
            throw new ExcepcionValidacion("sabadoSalida",
                "El sabado con horario distinto necesita hora de entrada Y de salida.");

        if (!general.Dias.Contains(DayOfWeek.Saturday))
            throw new ExcepcionValidacion("sabadoEntrada",
                "Hay horario de sabado pero el sabado no esta marcado en Dias. Marca el 6 o quita esas horas.");

        var sabado = Construir(sabadoEntrada, sabadoSalida, new[] { 6 });
        general.Dias.Remove(DayOfWeek.Saturday);

        if (general.Dias.Count == 0) return [sabado];

        general.Nombre = GenerarNombre(general);
        return [general, sabado];
    }

    public static string GenerarNombre(Horario horario)
    {
        var codigoDias = string.Join("", horario.Dias
            .OrderBy(IndiceDia)
            .Select(AbreviarDia));
        return string.Format(CultureInfo.InvariantCulture, "API {0:hh\\:mm}-{1:hh\\:mm} {2}",
            horario.HoraEntrada, horario.HoraSalida, codigoDias);
    }

    private static TimeSpan ParsearHora(string valor, string campo)
    {
        if (string.IsNullOrWhiteSpace(valor))
            throw new ExcepcionValidacion(campo, $"El campo {campo} es obligatorio.");

        if (!TimeSpan.TryParseExact(valor.Trim(), ["hh\\:mm", "h\\:mm", "hh\\:mm\\:ss"],
                CultureInfo.InvariantCulture, out var resultado))
            throw new ExcepcionValidacion(campo,
                $"El campo {campo} debe tener el formato HH:mm (24 horas). Recibido: '{valor}'.");

        if (resultado < TimeSpan.Zero || resultado >= TimeSpan.FromHours(24))
            throw new ExcepcionValidacion(campo, $"El campo {campo} debe estar entre 00:00 y 23:59.");

        return resultado;
    }

    private static List<DayOfWeek> ParsearDias(IEnumerable<int> dias)
    {
        if (dias == null || !dias.Any())
        {
            return [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday,
                    DayOfWeek.Thursday, DayOfWeek.Friday];
        }

        var resultado = new List<DayOfWeek>();
        foreach (var dia in dias.Distinct())
        {
            if (dia is < 1 or > 7)
                throw new ExcepcionValidacion("dias", $"Dia invalido: {dia}. Usa 1=lunes hasta 7=domingo.");
            resultado.Add(dia == 7 ? DayOfWeek.Sunday : (DayOfWeek)dia);
        }
        return resultado.OrderBy(IndiceDia).ToList();
    }

    private static int IndiceDia(DayOfWeek dia) => dia == DayOfWeek.Sunday ? 7 : (int)dia;

    private static string AbreviarDia(DayOfWeek dia) => dia switch
    {
        DayOfWeek.Monday => "L",
        DayOfWeek.Tuesday => "M",
        DayOfWeek.Wednesday => "X",
        DayOfWeek.Thursday => "J",
        DayOfWeek.Friday => "V",
        DayOfWeek.Saturday => "S",
        _ => "D"
    };
}

// ============================ Servicio de horarios ============================

/// <summary>
/// Crea en BioStar la cadena Schedule -&gt; Access Level -&gt; Access Group que
/// corresponde a un horario, reutilizando lo que ya exista con el mismo nombre.
/// </summary>
public class ServicioHorarios(ClienteBioStar cliente, ILogger<ServicioHorarios> log)
{
    private readonly ClienteBioStar _cliente = cliente;
    private readonly ILogger<ServicioHorarios> _log = log;

    public async Task<ResultadoHorario> GarantizarVariosAsync(List<Horario> horarios, CancellationToken ct)
    {
        var resultado = new ResultadoHorario();
        if (horarios == null || horarios.Count == 0)
            throw new ExcepcionValidacion("No se indico ningun horario.");

        var puertas = await _cliente.ListarPuertasAsync(ct);

        foreach (var horario in horarios)
        {
            resultado.Horarios.Add(await GarantizarHorarioAsync(horario, ct));

            if (puertas.Count == 0) continue;

            var nivelId = await GarantizarNivelAccesoAsync(horario, resultado.Horarios[^1].Id, puertas, ct);
            resultado.GruposAcceso.Add(await GarantizarGrupoAccesoAsync(horario, nivelId, ct));
        }

        resultado.Horario = resultado.Horarios.First();
        if (resultado.GruposAcceso.Count > 0) resultado.GrupoAcceso = resultado.GruposAcceso.First();

        if (puertas.Count == 0)
        {
            _log.LogWarning("BioStar no tiene puertas definidas: los horarios {Horarios} se crean pero " +
                            "no restringiran accesos.", resultado.NombresUnidos);
            resultado.Avisos.Add(
                "El horario se registro en BioStar, pero no restringe accesos porque no hay ninguna " +
                "puerta (Door) definida en el servidor. Para que se aplique, crea una puerta en BioStar 2 " +
                "y vuelve a dar de alta o actualizar a la persona.");
        }

        return resultado;
    }

    private async Task<ReferenciaNombrada> GarantizarHorarioAsync(Horario horario, CancellationToken ct)
    {
        var existentes = await _cliente.ListarHorariosAsync(ct);
        var yaCreado = BuscarPorNombre(existentes, horario.Nombre);
        if (yaCreado != null)
        {
            _log.LogInformation("Reutilizando el horario existente {Nombre}.", horario.Nombre);
            return yaCreado;
        }

        var nuevoId = await _cliente.CrearHorarioAsync(horario, ct);
        _log.LogInformation("Horario {Nombre} creado en BioStar con id {Id}.", horario.Nombre, nuevoId);
        return new ReferenciaNombrada(nuevoId, horario.Nombre);
    }

    private async Task<string> GarantizarNivelAccesoAsync(Horario horario, string horarioId,
        IReadOnlyList<ReferenciaNombrada> puertas, CancellationToken ct)
    {
        var nombre = $"NA {horario.Nombre}";
        var yaCreado = BuscarPorNombre(await _cliente.ListarNivelesAccesoAsync(ct), nombre);
        if (yaCreado != null) return yaCreado.Id;

        var nivelId = await _cliente.CrearNivelAccesoAsync(nombre, horarioId, puertas.Select(p => p.Id), ct);
        _log.LogInformation("Nivel de acceso {Nombre} creado con id {Id}.", nombre, nivelId);
        return nivelId;
    }

    private async Task<ReferenciaNombrada> GarantizarGrupoAccesoAsync(Horario horario, string nivelAccesoId, CancellationToken ct)
    {
        var nombre = $"GA {horario.Nombre}";
        var yaCreado = BuscarPorNombre(await _cliente.ListarGruposAccesoAsync(ct), nombre);
        if (yaCreado != null) return yaCreado;

        var grupoId = await _cliente.CrearGrupoAccesoAsync(nombre, nivelAccesoId, ct);
        _log.LogInformation("Grupo de acceso {Nombre} creado con id {Id}.", nombre, grupoId);
        return new ReferenciaNombrada(grupoId, nombre);
    }

    private static ReferenciaNombrada BuscarPorNombre(IReadOnlyList<ReferenciaNombrada> coleccion, string nombre) =>
        coleccion?.FirstOrDefault(r => string.Equals(r.Nombre?.Trim(), nombre?.Trim(), StringComparison.OrdinalIgnoreCase));
}

// ============================ Servicio de personas ============================

/// <summary>Alta y mantenimiento de personas: foto, rostro y turno.</summary>
public class ServicioUsuarios(
    ClienteBioStar cliente,
    ServicioHorarios horarios,
    ILogger<ServicioUsuarios> log)
{
    private readonly ClienteBioStar _cliente = cliente;
    private readonly ServicioHorarios _horarios = horarios;
    private readonly ILogger<ServicioUsuarios> _log = log;

    public async Task<Pagina<RespuestaPersonaFicha>> ListarAsync(string texto, int desplazamiento, int limite, CancellationToken ct)
    {
        var dEf = Math.Max(0, desplazamiento);
        var lEf = Math.Clamp(limite <= 0 ? 50 : limite, 1, 500);

        var pagina = await _cliente.BuscarPersonasAsync(texto, dEf, lEf, ct);
        return new Pagina<RespuestaPersonaFicha>(
            pagina.Elementos.Select(ARespuesta).ToList(), pagina.Total, dEf, lEf);
    }

    public async Task<RespuestaPersonaFicha> ObtenerAsync(string personaId, CancellationToken ct)
    {
        ExigirId(personaId);
        var persona = await _cliente.ObtenerPersonaAsync(personaId, ct);
        if (persona == null) throw new ExcepcionNoEncontrado($"No existe ninguna persona con id {personaId}.");
        return ARespuesta(persona);
    }

    public async Task<RespuestaValidarFoto> ValidarFotoAsync(string fotoBase64, CancellationToken ct)
    {
        var limpia = ValidadorFoto.Normalizar(fotoBase64);
        var rostro = await _cliente.DetectarRostroAsync(limpia, ct);

        if (rostro == null)
        {
            return new RespuestaValidarFoto
            {
                RostroDetectado = false,
                Mensaje = "BioStar no detecto un rostro utilizable en la imagen. Usa una foto de frente, " +
                          "con buena luz, el rostro centrado y sin gafas oscuras."
            };
        }

        if (!rostro.TienePlantillas)
        {
            return new RespuestaValidarFoto
            {
                RostroDetectado = true,
                RostroBase64 = rostro.ImagenNormalizada,
                Mensaje = "Se detecto el rostro, pero BioStar no pudo extraer la biometria. " +
                          "La persona no podria identificarse en el terminal con esta foto."
            };
        }

        return new RespuestaValidarFoto
        {
            RostroDetectado = true,
            RostroBase64 = rostro.ImagenNormalizada,
            Mensaje = "Rostro detectado correctamente."
        };
    }

    public async Task<RespuestaAltaPersona> CrearAsync(PeticionAltaPersona peticion, CancellationToken ct)
    {
        if (peticion == null) throw new ExcepcionValidacion("No se recibio ningun dato.");

        // 1. Validaciones locales antes de gastar llamadas contra BioStar.
        var nombre = peticion.Nombre?.Trim();
        if (string.IsNullOrWhiteSpace(nombre))
            throw new ExcepcionValidacion("nombre", "El nombre es obligatorio.");

        ValidarEmail(peticion.Email);

        var fotoLimpia = ValidadorFoto.Normalizar(peticion.FotoBase64);
        var conHorario = peticion.HoraEntrada != null && peticion.HoraSalida != null;
        List<Horario> horariosPedidos = null;
        if (conHorario)
            horariosPedidos = ValidadorHorario.ConstruirMultiples(
                peticion.HoraEntrada, peticion.HoraSalida, peticion.Dias,
                peticion.SabadoEntrada, peticion.SabadoSalida);

        // 2. BioStar confirma que la foto sirve; si no, nada se crea.
        var rostro = await _cliente.DetectarRostroAsync(fotoLimpia, ct);

        if (rostro == null)
            throw new ExcepcionValidacion("fotoBase64",
                "BioStar no detecto un rostro utilizable en la foto. La persona no se creo. " +
                "Usa una imagen de frente, con buena luz y el rostro centrado.");

        if (!rostro.TienePlantillas)
            throw new ExcepcionValidacion("fotoBase64",
                "BioStar detecto el rostro pero no pudo extraer la biometria de esta foto, " +
                "asi que la persona no podria marcar. La persona no se creo. " +
                "Prueba con una imagen mas nitida, de frente y bien iluminada.");

        // 3. Horarios: Schedule, nivel y grupo de acceso (si hay torniquetes/puertas).
        var resultadoHorario = conHorario ? await _horarios.GarantizarVariosAsync(horariosPedidos, ct) : null;

        var persona = new Persona
        {
            Id = peticion.Id?.Trim(),
            Nombre = nombre,
            Email = peticion.Email?.Trim(),
            Telefono = peticion.Telefono?.Trim(),
            FotoBase64 = fotoLimpia,
            GrupoUsuarioId = peticion.GrupoUsuarioId?.Trim(),
            Deshabilitado = peticion.Deshabilitado,
            FechaInicio = peticion.FechaInicio ?? DateTime.Today,
            FechaExpiracion = peticion.FechaExpiracion
        };

        if (resultadoHorario != null) persona.GruposAcceso.AddRange(resultadoHorario.GruposAcceso);

        // 4. Alta con la biometria facial ya incluida.
        var idCreado = await _cliente.CrearPersonaAsync(persona, rostro, ct);
        _log.LogInformation("Persona {Nombre} creada con id {Id} y horarios {Horarios}.",
            nombre, idCreado, resultadoHorario?.NombresUnidos ?? "(sin horario)");

        var respuesta = new RespuestaAltaPersona
        {
            UsuarioId = idCreado,
            Nombre = nombre,
            RostroEnrolado = true,
            HorarioNombre = resultadoHorario?.NombresUnidos,
            GrupoAccesoId = resultadoHorario?.GrupoAcceso?.Id,
            GrupoAccesoNombre = resultadoHorario?.GrupoAcceso?.Nombre
        };

        if (resultadoHorario != null) respuesta.Avisos.AddRange(resultadoHorario.Avisos);
        await AnadirAvisoDeHardwareAsync(respuesta, ct);
        return respuesta;
    }

    public async Task<RespuestaAltaPersona> ActualizarAsync(string personaId, PeticionActualizarPersona peticion, CancellationToken ct)
    {
        ExigirId(personaId);
        if (peticion == null) throw new ExcepcionValidacion("No se recibio ningun dato.");

        var persona = await _cliente.ObtenerPersonaAsync(personaId, ct);
        if (persona == null) throw new ExcepcionNoEncontrado($"No existe ninguna persona con id {personaId}.");

        if (!string.IsNullOrWhiteSpace(peticion.Nombre)) persona.Nombre = peticion.Nombre.Trim();
        if (peticion.Email != null) persona.Email = peticion.Email.Trim();
        if (peticion.Telefono != null) persona.Telefono = peticion.Telefono.Trim();
        if (peticion.Deshabilitado.HasValue) persona.Deshabilitado = peticion.Deshabilitado.Value;
        if (peticion.FechaExpiracion.HasValue) persona.FechaExpiracion = peticion.FechaExpiracion;

        // Foto: solo se toca la biometria si llega una imagen nueva.
        RostroDetectado rostro = null;
        if (!string.IsNullOrWhiteSpace(peticion.FotoBase64))
        {
            var fotoLimpia = ValidadorFoto.Normalizar(peticion.FotoBase64);
            rostro = await _cliente.DetectarRostroAsync(fotoLimpia, ct);

            if (rostro == null || !rostro.TienePlantillas)
                throw new ExcepcionValidacion("fotoBase64",
                    "BioStar no detecto un rostro utilizable en la foto nueva. " +
                    "No se modifico nada; la biometria anterior sigue intacta.");

            persona.FotoBase64 = fotoLimpia;
        }

        var respuesta = new RespuestaAltaPersona
        {
            UsuarioId = persona.Id,
            Nombre = persona.Nombre,
            RostroEnrolado = rostro != null || persona.TieneRostroEnrolado
        };

        // Horario: solo se recalcula si llegan ambas horas.
        if (!string.IsNullOrWhiteSpace(peticion.HoraEntrada) && !string.IsNullOrWhiteSpace(peticion.HoraSalida))
        {
            var horariosPedidos = ValidadorHorario.ConstruirMultiples(
                peticion.HoraEntrada, peticion.HoraSalida, peticion.Dias,
                peticion.SabadoEntrada, peticion.SabadoSalida);
            var resultadoHorario = await _horarios.GarantizarVariosAsync(horariosPedidos, ct);

            respuesta.HorarioNombre = resultadoHorario.NombresUnidos;
            respuesta.Avisos.AddRange(resultadoHorario.Avisos);

            persona.GruposAcceso.Clear();
            persona.GruposAcceso.AddRange(resultadoHorario.GruposAcceso);

            if (resultadoHorario.GrupoAcceso != null)
            {
                respuesta.GrupoAccesoId = resultadoHorario.GrupoAcceso.Id;
                respuesta.GrupoAccesoNombre = resultadoHorario.GrupoAcceso.Nombre;
            }
        }

        await _cliente.ActualizarPersonaAsync(persona, rostro, ct);
        _log.LogInformation("Persona {Id} actualizada.", personaId);
        return respuesta;
    }

    public async Task EliminarAsync(string personaId, CancellationToken ct)
    {
        ExigirId(personaId);

        var persona = await _cliente.ObtenerPersonaAsync(personaId, ct);
        if (persona == null) throw new ExcepcionNoEncontrado($"No existe ninguna persona con id {personaId}.");

        await _cliente.EliminarPersonaAsync(personaId, ct);
        _log.LogInformation("Persona {Id} eliminada de BioStar.", personaId);
    }

    private async Task AnadirAvisoDeHardwareAsync(RespuestaAltaPersona respuesta, CancellationToken ct)
    {
        var dispositivos = await _cliente.ListarDispositivosAsync(ct);
        if (dispositivos.Any(d => d.SoportaRostroDesdeImagen)) return;

        respuesta.RostroEnrolado = false;
        respuesta.Avisos.Add(
            "Ningun terminal registrado admite enrolamiento facial desde una imagen (Visual Face). " +
            "La foto quedo guardada en la ficha, pero la persona debera registrar su rostro " +
            "directamente en el equipo para poder marcar.");
    }

    private static void ExigirId(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ExcepcionValidacion("id", "El id de la persona es obligatorio.");
    }

    private static void ValidarEmail(string email)
    {
        var limpio = email?.Trim() ?? "";
        if (limpio.Length == 0)
            throw new ExcepcionValidacion("email", "El correo es obligatorio.");

        var arroba = limpio.IndexOf('@');
        if (arroba <= 0 || arroba == limpio.Length - 1 ||
            limpio.IndexOf('@', arroba + 1) >= 0 ||
            !limpio[(arroba + 1)..].Contains('.') ||
            limpio.Any(char.IsWhiteSpace))
            throw new ExcepcionValidacion("email", $"El correo '{limpio}' no tiene un formato valido.");
    }

    private static RespuestaPersonaFicha ARespuesta(Persona p) => new()
    {
        Id = p.Id,
        Nombre = p.Nombre,
        Email = p.Email,
        Telefono = p.Telefono,
        Deshabilitado = p.Deshabilitado,
        TieneRostroEnrolado = p.TieneRostroEnrolado,
        FechaInicio = p.FechaInicio,
        FechaExpiracion = p.FechaExpiracion,
        GruposAcceso = p.GruposAcceso.Select(g => g.Nombre).ToList()
    };
}

// ============================ Servicio de eventos ============================

/// <summary>
/// Consulta de marcaciones: listados, resumen del dia, resumen de rango,
/// reporte general y exportacion CSV, con la regla de la tecla T&amp;A.
/// </summary>
public class ServicioEventos(
    ClienteBioStar cliente,
    IOptions<OpcionesBioStar> opciones,
    IOptions<OpcionesEventos> opcionesEventos,
    ILogger<ServicioEventos> log)
{
    private readonly ClienteBioStar _cliente = cliente;
    private readonly OpcionesBioStar _opciones = opciones.Value;
    private readonly OpcionesEventos _reglas = opcionesEventos.Value;
    private readonly ILogger<ServicioEventos> _log = log;

    private const int LimiteMaximo = 5000;
    private const int MaximoDiasRango = 62;
    private const int TeclaEntrada = 1;
    private const int TeclaSalida = 2;

    private TimeZoneInfo Zona => ZonaHorariaHelper.Resolver(_opciones.ZonaHoraria);

    public async Task<IReadOnlyList<RespuestaEvento>> BuscarAsync(
        DateTime desde, DateTime hasta, string personaId, int limite, CancellationToken ct)
    {
        var eventos = await ObtenerEventosAsync(desde, hasta, personaId, limite, ct);
        MarcarEntradasYSalidas(eventos, _reglas.ExigirTeclaTna);
        return eventos.Select(ARespuestaEvento).ToList();
    }

    public async Task<RespuestaResumenDia> ResumenDeHoyAsync(string personaId, CancellationToken ct)
    {
        // El "hoy" es el de la zona de BioStar, no el del servidor de esta API.
        var hoy = ZonaHorariaHelper.HoyEnZona(Zona);
        var eventos = await ObtenerEventosAsync(hoy, hoy.AddDays(1).AddTicks(-1), personaId, 500, ct);
        MarcarEntradasYSalidas(eventos, _reglas.ExigirTeclaTna);

        var marcaciones = eventos.Where(e => e.EsMarcacionValida).ToList();
        var fallidos = eventos.Count(e => e.Tipo is TipoEvento.AutenticacionFallida or TipoEvento.AccesoDenegado);

        var entrada = eventos.FirstOrDefault(e => e.Rol == RolMarcacion.Entrada);
        var salida = eventos.LastOrDefault(e => e.Rol == RolMarcacion.Salida);

        double? horas = null;
        if (entrada != null && salida != null && salida.FechaHora > entrada.FechaHora)
            horas = Math.Round((salida.FechaHora - entrada.FechaHora).TotalHours, 2);

        var respuesta = new RespuestaResumenDia
        {
            UsuarioId = personaId,
            UsuarioNombre = eventos.Select(e => e.UsuarioNombre).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)),
            Fecha = hoy.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TotalEventos = eventos.Count,
            Marcaciones = marcaciones.Count,
            IntentosFallidos = fallidos,
            PrimeraEntrada = FormatearHora(entrada?.FechaHora),
            UltimaSalida = FormatearHora(salida?.FechaHora),
            HorasEnSitio = horas
        };
        respuesta.Avisos.AddRange(ConstruirAvisos(eventos, entrada != null, salida != null));
        respuesta.Eventos.AddRange(eventos.Select(ARespuestaEvento));
        return respuesta;
    }

    public async Task<RespuestaResumenRango> ResumenRangoAsync(string personaId, DateTime desde, DateTime hasta, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(personaId))
            throw new ExcepcionValidacion("usuarioId", "El id de la persona es obligatorio para el reporte.");

        var (inicio, fin) = Ordenar(desde, hasta);
        if ((fin - inicio).TotalDays > MaximoDiasRango)
            throw new ExcepcionValidacion($"El rango maximo es de {MaximoDiasRango} dias. Pide el reporte por meses separados.");

        var eventos = await ObtenerEventosAsync(inicio, fin.AddDays(1).AddTicks(-1), personaId, LimiteMaximo, ct);
        MarcarEntradasYSalidas(eventos, _reglas.ExigirTeclaTna);

        var respuesta = new RespuestaResumenRango
        {
            UsuarioId = personaId.Trim(),
            UsuarioNombre = eventos.Select(e => e.UsuarioNombre).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)),
            Desde = inicio.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Hasta = fin.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TotalEventos = eventos.Count,
            Marcaciones = eventos.Count(e => e.EsMarcacionValida),
            IntentosFallidos = eventos.Count(e => e.Tipo is TipoEvento.AutenticacionFallida or TipoEvento.AccesoDenegado)
        };

        double horasTotales = 0;
        for (var dia = inicio; dia <= fin; dia = dia.AddDays(1))
        {
            var delDia = eventos.Where(e => e.FechaHora.Date == dia).OrderBy(e => e.FechaHora).ToList();
            var entrada = delDia.FirstOrDefault(e => e.Rol == RolMarcacion.Entrada);
            var salida = delDia.LastOrDefault(e => e.Rol == RolMarcacion.Salida);

            double? horas = null;
            if (entrada != null && salida != null && salida.FechaHora > entrada.FechaHora)
            {
                horas = Math.Round((salida.FechaHora - entrada.FechaHora).TotalHours, 2);
                horasTotales += horas.Value;
            }

            respuesta.Dias.Add(new RespuestaDiaResumen
            {
                Fecha = dia.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Marcaciones = delDia.Count(e => e.EsMarcacionValida),
                PrimeraEntrada = FormatearHora(entrada?.FechaHora),
                UltimaSalida = FormatearHora(salida?.FechaHora),
                HorasEnSitio = horas
            });
        }

        if (respuesta.Marcaciones > 0) respuesta.HorasTotales = Math.Round(horasTotales, 2);

        respuesta.Avisos.AddRange(ConstruirAvisos(eventos,
            respuesta.Dias.Any(d => d.PrimeraEntrada != null),
            respuesta.Dias.Any(d => d.UltimaSalida != null)));
        return respuesta;
    }

    public async Task<RespuestaReporteGeneral> ReporteGeneralAsync(DateTime desde, DateTime hasta, string texto, int limite, CancellationToken ct)
    {
        var (inicio, fin) = Ordenar(desde, hasta);
        if ((fin - inicio).TotalDays > MaximoDiasRango)
            throw new ExcepcionValidacion($"El rango maximo es de {MaximoDiasRango} dias. Pide el reporte por meses separados.");

        var eventos = await ObtenerEventosAsync(inicio, fin.AddDays(1).AddTicks(-1), null, limite, ct);
        MarcarEntradasYSalidas(eventos, _reglas.ExigirTeclaTna);

        var filtro = texto?.Trim() ?? "";
        var respuesta = new RespuestaReporteGeneral
        {
            Desde = inicio.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Hasta = fin.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        };

        double horasGranTotal = 0;
        var conHoras = 0;

        var grupos = eventos
            .Where(e => !string.IsNullOrEmpty(e.UsuarioId))
            .GroupBy(e => e.UsuarioId)
            .OrderBy(g => g.Select(e => e.UsuarioNombre).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)))
            .ToList();

        foreach (var grupo in grupos)
        {
            var delUsuario = grupo.OrderBy(e => e.FechaHora).ToList();
            var nombre = delUsuario.Select(e => e.UsuarioNombre).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));

            if (filtro.Length > 0 &&
                nombre?.IndexOf(filtro, StringComparison.OrdinalIgnoreCase) < 0 &&
                grupo.Key.IndexOf(filtro, StringComparison.OrdinalIgnoreCase) < 0) continue;

            var fila = new RespuestaUsuarioReporte
            {
                UsuarioId = grupo.Key,
                UsuarioNombre = nombre,
                Marcaciones = delUsuario.Count(e => e.EsMarcacionValida),
                IntentosFallidos = delUsuario.Count(e => e.Tipo is TipoEvento.AutenticacionFallida or TipoEvento.AccesoDenegado)
            };

            double horasPersona = 0;
            for (var dia = inicio; dia <= fin; dia = dia.AddDays(1))
            {
                var delDia = delUsuario.Where(e => e.FechaHora.Date == dia).ToList();
                var entrada = delDia.FirstOrDefault(e => e.Rol == RolMarcacion.Entrada);
                var salida = delDia.LastOrDefault(e => e.Rol == RolMarcacion.Salida);

                if (delDia.Any(e => e.EsMarcacionValida)) fila.DiasConMarca++;

                if (entrada != null && salida != null && salida.FechaHora > entrada.FechaHora)
                    horasPersona += Math.Round((salida.FechaHora - entrada.FechaHora).TotalHours, 2);
            }

            if (fila.Marcaciones > 0)
            {
                fila.HorasTotales = Math.Round(horasPersona, 2);
                horasGranTotal += horasPersona;
                conHoras++;
            }

            if (fila.Marcaciones == 0 && fila.IntentosFallidos == 0) continue;

            var primera = delUsuario.Where(e => e.EsMarcacionValida).OrderBy(e => e.FechaHora).FirstOrDefault();
            var ultima = delUsuario.Where(e => e.EsMarcacionValida).OrderByDescending(e => e.FechaHora).FirstOrDefault();
            fila.PrimeraMarca = FormatearFechaHora(primera?.FechaHora);
            fila.UltimaMarca = FormatearFechaHora(ultima?.FechaHora);

            respuesta.Usuarios.Add(fila);
        }

        respuesta.TotalPersonas = respuesta.Usuarios.Count;
        if (conHoras > 0) respuesta.TotalHoras = Math.Round(horasGranTotal, 2);

        if (respuesta.Usuarios.Count == 0)
            respuesta.Avisos.Add("No hay marcaciones en el periodo" + (filtro.Length > 0 ? $" para '{filtro}'." : "."));

        return respuesta;
    }

    public async Task<byte[]> ExportarCsvAsync(DateTime desde, DateTime hasta, string personaId, int limite, CancellationToken ct)
    {
        var eventos = await ObtenerEventosAsync(desde, hasta, personaId, limite, ct);
        MarcarEntradasYSalidas(eventos, _reglas.ExigirTeclaTna);

        var sb = new StringBuilder();
        sb.AppendLine("fecha_hora;usuario_id;usuario_nombre;dispositivo;tipo;rol;evento;codigo");

        foreach (var ev in eventos)
        {
            sb.Append(ValidadorFoto.EscaparCsv(ev.FechaHora.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))).Append(';');
            sb.Append(ValidadorFoto.EscaparCsv(ev.UsuarioId)).Append(';');
            sb.Append(ValidadorFoto.EscaparCsv(ev.UsuarioNombre)).Append(';');
            sb.Append(ValidadorFoto.EscaparCsv(ev.DispositivoNombre)).Append(';');
            sb.Append(ValidadorFoto.EscaparCsv(DescribirTipo(ev.Tipo))).Append(';');
            sb.Append(ValidadorFoto.EscaparCsv(DescribirRol(ev.Rol))).Append(';');
            sb.Append(ValidadorFoto.EscaparCsv(ev.NombreEvento)).Append(';');
            sb.AppendLine(ValidadorFoto.EscaparCsv(ev.CodigoEvento));
        }

        // BOM UTF-8 para que Excel respete los acentos.
        return new UTF8Encoding(true).GetBytes(sb.ToString());
    }

    // ------------------------------ Internos ------------------------------

    private static (DateTime, DateTime) Ordenar(DateTime desde, DateTime hasta)
    {
        var inicio = desde.Date;
        var fin = hasta.Date;
        return fin < inicio ? (fin, inicio) : (inicio, fin);
    }

    private async Task<List<Evento>> ObtenerEventosAsync(DateTime desde, DateTime hasta, string personaId, int limite, CancellationToken ct)
    {
        if (hasta < desde) (desde, hasta) = (hasta, desde);
        var limiteEfectivo = Math.Clamp(limite <= 0 ? 500 : limite, 1, LimiteMaximo);

        _log.LogInformation("Buscando eventos entre {Desde:yyyy-MM-dd HH:mm} y {Hasta:yyyy-MM-dd HH:mm} " +
                            "(usuario={Usuario}, limite={Limite}).",
            desde, hasta, personaId ?? "todos", limiteEfectivo);

        var eventos = await _cliente.BuscarEventosAsync(desde, hasta, personaId, limiteEfectivo, ct);
        return eventos.OrderBy(e => e.FechaHora).ToList();
    }

    /// <summary>
    /// Determina el papel de cada marcacion. En modo estricto (recomendado) solo
    /// cuenta ENTRADA o SALIDA la marcacion con tecla T&amp;A 1 o 2 pulzada en el
    /// terminal; el resto queda como marcacion intermedia.
    /// </summary>
    internal static void MarcarEntradasYSalidas(List<Evento> eventos, bool exigirTeclaTna)
    {
        var grupos = eventos
            .Where(e => e.EsMarcacionValida)
            .GroupBy(e => (Dia: e.FechaHora.Date, Usuario: e.UsuarioId));

        foreach (var grupo in grupos)
        {
            var delDia = grupo.OrderBy(e => e.FechaHora).ToList();

            foreach (var ev in delDia)
            {
                ev.Rol = ev.TeclaTna switch
                {
                    TeclaEntrada => RolMarcacion.Entrada,
                    TeclaSalida => RolMarcacion.Salida,
                    _ => RolMarcacion.Intermedia
                };
            }

            if (exigirTeclaTna) continue;

            // Compatibilidad: solo se deduce por orden si nadie declaro el sentido ese dia.
            if (delDia.Any(e => e.TeclaTna.HasValue)) continue;

            delDia[0].Rol = RolMarcacion.Entrada;
            if (delDia.Count > 1) delDia[^1].Rol = RolMarcacion.Salida;
        }
    }

    private List<string> ConstruirAvisos(List<Evento> eventos, bool hayEntrada, bool haySalida)
    {
        var avisos = new List<string>();

        var sinTecla = eventos.Count(e => e.EsMarcacionValida && !e.TeclaTna.HasValue);
        if (sinTecla > 0 && _reglas.ExigirTeclaTna)
        {
            avisos.Add($"{sinTecla} marcacion(es) se registraron sin pulsar tecla ENTRADA/SALIDA y no se " +
                        "contaron como entrada ni salida. Pide al personal que pulse su tecla antes de " +
                        "acercar el rostro; asi un paso accidental frente al biometrico no abre ni cierra la jornada.");
        }

        if (hayEntrada && !haySalida)
            avisos.Add("Hay entrada pero falta la salida: la jornada quedo sin cerrar.");

        if (!hayEntrada && eventos.Any(e => e.EsMarcacionValida))
            avisos.Add("No hay ninguna entrada con tecla declarada en el periodo consultado.");

        return avisos;
    }

    internal static RespuestaEvento ARespuestaEvento(Evento ev) => new()
    {
        FechaHora = ev.FechaHora,
        FechaHoraServidor = ev.FechaHoraServidor,
        UsuarioId = ev.UsuarioId,
        UsuarioNombre = ev.UsuarioNombre,
        Dispositivo = ev.DispositivoNombre,
        Tipo = DescribirTipo(ev.Tipo),
        Rol = DescribirRol(ev.Rol),
        Evento = ev.NombreEvento,
        Descripcion = ev.Descripcion,
        CodigoEvento = ev.CodigoEvento
    };

    private static string DescribirTipo(TipoEvento tipo) => tipo switch
    {
        TipoEvento.AutenticacionExitosa => "Autenticacion correcta",
        TipoEvento.AutenticacionFallida => "Autenticacion fallida",
        TipoEvento.AccesoDenegado => "Acceso denegado",
        TipoEvento.Puerta => "Puerta",
        TipoEvento.Sistema => "Sistema",
        _ => "Desconocido"
    };

    private static string DescribirRol(RolMarcacion rol) => rol switch
    {
        RolMarcacion.Entrada => "Entrada",
        RolMarcacion.Salida => "Salida",
        RolMarcacion.Intermedia => "Marcacion",
        _ => ""
    };

    private static string FormatearHora(DateTime? valor) =>
        valor?.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    private static string FormatearFechaHora(DateTime? valor) =>
        valor?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
