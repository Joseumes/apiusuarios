# 02 — PLAN DE DESARROLLO
### ApiBioStarPura — cómo está hecha, cómo se compila y cómo se mantiene

---

## 1. Stack elegido

| Pieza | Elección | Por qué |
|---|---|---|
| Lenguaje | C# 12 | Ya está el SDK de .NET 8 en la máquina |
| Runtime | .NET 8 (LTS) | Soporte largo, publicable self-contained |
| Servidor HTTP | Kestrel (ASP.NET Core) | Liviano, no requiere IIS ni carpeta wwwroot |
| Base local | SQLite (Microsoft.Data.Sqlite) | Un archivo junto al .exe, cero instalaciones |
| Servicio Windows | Microsoft.Extensions.Hosting.WindowsServices | Se instala con `sc create` |
| Swagger / CORS / Web | **NO** | El pedido: "nada visual, solo la API" |

## 2. Estructura del código

```
codigo/
├── ApiBioStarPura.csproj
├── Program.cs            ← arranque, pipeline seguro y clave maestra
├── appsettings.json      ← configuración (BioStar, Seguridad, Eventos)
├── Dominio.cs            ← modelos (Persona, Evento, Horario…) + excepciones
├── Opciones.cs           ← configuración enlazada + DTOs de entrada/salida
├── Infraestructura.cs    ← ZonaHorariaHelper, ValidadorFoto, mapeadores JSON
├── ClienteBioStar.cs     ← FábricaHttp + GestorSesion + ClienteBioStar
├── AlmacenLocal.cs       ← SQLite: claves externas (hash) + bitácora
├── Servicios.cs          ← ValidadorHorario + ServicioHorarios + ServicioUsuarios + ServicioEventos
├── Seguridad.cs          ← ManejadorErrores + FiltroIps + ApiKey + LimitadorPorIp
└── Controladores.cs      ← Salud, Config, Dispositivos, Usuarios, Eventos, Claves
```

Regla de la casa: **solo `ClienteBioStar.cs` conoce las rutas y los formatos
de BioStar**. El resto del código habla de personas, eventos y horarios.
Toda excepción se traduce a ProblemDetails (RFC 7807) con mensaje en español.

## 3. Seguridad, capa por capa (resumen para el administrador)

1. **Escucha en IPv4**: Kestrel en `http://0.0.0.0:5090` para permitir acceso por la IP LAN del servidor.
2. **Filtro de red** (defensa en profundidad):
   - `Seguridad:PermitirRedLocal` permite clientes dentro de las subredes IPv4 configuradas en las interfaces activas de la máquina.
   - `Seguridad:IpsPermitidas` acepta IPs puntuales y rangos IPv4 CIDR para autorizar otras subredes enrutadas; `"*"` abre a cualquier IP — evitar.
   - El firewall de Windows también debe limitar TCP 5090 al perfil Privado y `LocalSubnet`.
   - Las opciones se leen al iniciar; reinicia el servicio después de modificarlas.
3. **API Key obligatoria** en todo excepto `/api/v1/salud`:
   - **Clave maestra** (`Seguridad:ApiKey`): poder total. Si arranca sin clave,
     la API genera una criptográfica, la guarda en `appsettings.json` y la
     imprime una vez en consola.
   - **Claves externas**: las crea la maestra vía `POST /api/v1/claves`. Pueden
     ser de **lectura** (solo GET) o de **escritura**. En SQLite se guarda
     **solo su hash SHA-256**: quien robe la base no obtiene claves.
   - La maestra se compara **en tiempo constante**
     (`CryptographicOperations.FixedTimeEquals`) para impedir ataques por tiempo.
4. **Limitador de tasa**: máx `PeticionesPorMinuto` (120) por IP → 429.
5. **Cuerpo máximo**: 10 MB por petición (sobra para fotos, no para ataques).
6. **Sin CORS, sin archivos estáticos, sin Swagger**: nada que abrir en un navegador.
7. **Errores uniformes**: códigos HTTP correctos y mensajes útiles; nunca
   pilas de excepciones al consumidor.
8. **Bitácora de auditoría** en SQLite (`Bitacora`): fecha, IP, clave usada,
   método, ruta, código de respuesta y milisegundos. Se recorta a ~50 mil filas.
9. **Resiliencia BioStar**: los 401 de BioStar disparan re-login + 1 reintento
   automático; cambiar el servidor descarta la sesión y reloguea.
10. **TLS**: el certificado autofirmado de BioStar se acepta solo para su host;
    si se configura `HuellaCertificado`, se exige exactamente ese certificado
    (previene "hombre en medio").
11. La contraseña de BioStar nunca sale por la API: `GET config` devuelve
    `tienePassword: true`, jamás su valor.

## 4. Fases del desarrollo

| # | Fase | Estado |
|---|---|---|
| 1 | Lectura del sistema anterior (VB.NET) para copiar el protocolo BioStar | ✅ |
| 2 | Proyecto nuevo en C#: csproj + appsettings | ✅ |
| 3 | Núcleo BioStar: sesión, foto→rostro, personas, eventos, horarios | ✅ |
| 4 | Seguridad: filtro de IPs, API key, limitador, auditoría | ✅ |
| 5 | Controladores y errores uniformes | ✅ |
| 6 | Compilación limpia (0 errores / 0 advertencias) | ✅ |
| 7 | Pruebas locales: salud, 401/403/404, claves externas, límite de tasa | ✅ |
| 8 | Publicación + servicio Windows en la máquina de BioStar | ⬜ (scripts listos) |
| 9 | Prueba contra BioStar real (alta con foto, marcaciones) | ⬜ (en la máquina objetivo) |

## 5. Compilar y publicar

```bat
:: Desarrollo rápido (compila y corre en consola)
cd C:\Users\Soporte\Downloads\ApiUsuarios\ApiBioStarPura\codigo
dotnet run -c Release --no-build

:: Publicación definitiva (no depende del .NET instalado)
dotnet publish -c Release -r win-x64 --self-contained true -o ..\despliegue
```

Listo para usar: `scripts\publicar.bat`.

## 6. Mantenimiento

- **Configuración**: no edites `appsettings.json` a mano para el servidor
  BioStar; usa `PUT /api/v1/config/biostar` (valida y persiste).
- **Claves externas**: solo por API (`/api/v1/claves`), nunca a mano en la base.
- **Bitácora**: consultable con cualquier navegador SQLite (tabla `Bitacora`).
- **Actualizar la API**: detener el servicio → reemplazar la carpeta
  `despliegue` → arrancar. `datos-locales.db` y `appsettings.json` viven junto
  al .exe: **haz copia antes de actualizar**.
- **Versiones**: numera los deploys por carpeta copia
  (p. ej. `despliegue-2026-11-04/`).
