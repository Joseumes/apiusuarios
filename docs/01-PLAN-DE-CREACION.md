# 01 — PLAN DE CREACIÓN
### API BioStar Pura (usuarios de BioStar 2 · solo API · red local)

Fecha: 2026-11-04 · Proyecto: `ApiBioStarPura` (.NET 8) · Sustituye a la versión con portal web: ahora es **solo API, nada visual, disponible en red local autorizada**.

---

## 1. ¿Por qué se crea esta API?

BioStar 2 es un sistema cerrado: para dar de alta a una persona hay que entrar a
su consola web, llenar formularios, subir la foto a mano y esperar a que el
rostro se registre. Eso:

- es lento cuando se registran varias personas al día,
- obliga a dar acceso a la consola completa a todo el mundo (demasiado poder),
- no se puede automatizar desde otros programas (checador web, reportes, nómina).

La API existe para **tender un puente seguro**: otros programas (o una persona
con Postman) envían JSON, la API hace el trabajo contra el servidor BioStar y
devuelve una respuesta limpia.

## 2. ¿Para qué sirve? (alcance)

| Capacidad | ¿La maneja? |
|---|---|
| Dar de alta personas **con foto → rostro enrolado sin pasar por el terminal** | Sí |
| Cambiar datos, re-enrolar rostro, deshabilitar, eliminar | Sí |
| Consultar terminales (dispositivos) conectados | Sí |
| Consultar **marcaciones** (entradas/salidas) y reportes de asistencia | Sí |
| Exportar marcaciones a CSV para Excel | Sí (la API arma el CSV) |
| Apuntar la API a otro servidor BioStar **sin reiniciar** | Sí (propia de la API) |
| Crear **horarios de turno** (Schedule → Nivel → Grupo de acceso) | Sí |

Lo que **NO** hace (a propósito, para mantenerla pequeña y segura):

- No tiene páginas ni pantallas: **no hay nada visual que mostrar**.
- No guarda datos de personas: **viven solo en BioStar**.
- Escucha en `0.0.0.0:5090` para aceptar conexiones IPv4 de la LAN, pero el filtro de IPs solo autoriza las IPs configuradas y las subredes locales. No se debe exponer a Internet.
- Toda petición protegida requiere la cabecera `X-Api-Key` (token): clave maestra o clave externa con hash SHA-256.

## 3. ¿Cómo funciona? (la idea en 20 segundos)

```
   Postman / otro programa                (servidor o cliente LAN autorizado)
        │  JSON  + cabecera X-Api-Key
        ▼
   ┌──────────────────────────┐
   │      API BioStar Pura    │  .NET 8 · Kestrel
   │  (0.0.0.0:5090)          │  1) ¿IP autorizada?   → si no, 403
   │                          │  2) ¿token válido?    → si no, 401
   │                          │  3) ¿respeta el límite? → si no, 429
   │                          │  4) ejecuta y AUDITA en SQLite
   └──────────┬───────────────┘
              │  HTTPS + bs-session-id
              ▼
   ┌──────────────────────────┐
   │   Servidor BioStar 2     │  https://172.17.0.100
   │ (máquina donde también   │  ahí viven personas, marcaciones,
   │  corre esta API)         │  biometría, puertas, horarios
   └──────────────────────────┘
```

La API **nunca** le pide a nadie el usuario/contraseña de BioStar: los tiene
guardados ella misma (`appsettings.json`) y hace el login sola, como un
usuario técnico más. Cuando BioStar le contesta "sesión caducada", la API
reloguea y reintenta sin que el consumidor se entere.

## 4. ¿Cómo fluyen los datos? (paso a paso)

### Flujo A — Alta de una persona con foto (el más importante)

1. **Entrada**: `POST /api/v1/usuarios` con JSON: nombre, correo,
   `fotoBase64` (foto de frente) y, si se quiere, horario del turno.
2. La API valida la foto **localmente** (base64 válido, JPEG/PNG/BMP, 1 KB a 4 MB).
3. La envía a BioStar (`PUT api/users/check/upload_picture` con un bloque
   `template_ex_picture`): BioStar la analiza y devuelve el **recorte del
   rostro + la plantilla facial**.
   - Si no detecta rostro → error 400 y **no se crea nada**.
4. (Opcional) Si vino horario, la API crea el turno en BioStar como
   `Schedule` → `Access Level` → `Access Group`, reutilizando los que ya
   existan con el mismo nombre.
5. La API envía el alta a BioStar (`POST api/users`) con nombre, correo,
   teléfono, foto, grupo, fechas y las **plantillas del rostro** dentro de
   `credentials.visualFaces` (bloques `credential_bin_type` 5/9 y
   `template_ex_normalized_image`).
6. Si no se pidió `id`, BioStar no siempre autoasigna: la API calcula el
   siguiente número libre antes de crear.
7. **Salida**: JSON con el id de la persona, su nombre, si quedó enrolada,
   el horario asignado y avisos (por ejemplo, si ningún terminal admite
   enrolamiento facial desde imagen).

### Flujo B — Consulta de asistencia

1. **Entrada**: `GET /api/v1/eventos/hoy/25` (o un rango de fechas).
2. La API hace login en BioStar (sesión `bs-session-id`) y contra
   `POST api/events/search` pide los eventos del rango. El rango se calcula
   según `ZonaHoraria` + `ConvertirHoraUtc` (los "Z" de BioStar se tratan
   según la configuración vigente).
3. Cada evento se traduce con el catálogo real (`GET api/event_types`:
   VERIFY_SUCCESS_ID_FACE, VERIFY_FAIL, UNLOCKED, etc.) y se clasifica:
   autenticación correcta / fallida / puerta / sistema.
4. Con las **teclas T&A** del terminal (1 = ENTRADA, 2 = SALIDA) se decide
   qué cuenta como entrada y qué como salida. En modo estricto (configuración
   `ExigirTeclaTna: true`), una marcación sin tecla queda como "intermedia":
   un paso accidental frente a la cámara no abre ni cierra la jornada.
5. **Salida**: JSON con la lista de eventos más el resumen: primera entrada,
   última salida, horas en el sitio y avisos (falta salida, marcaciones sin tecla).

### Flujo C — Cambio de servidor (sin reiniciar)

`PUT /api/v1/config/biostar` → si cambió la forma de conectar, la API descarta
la sesión vieja, reloguea contra el nuevo servidor, comprueba que responde y
guarda todo en `appsettings.json` para sobrevivir al reinicio.
Solo la **clave maestra** puede hacer esto.

---

## 5. Recorrido técnico de una petición (lo que nadie ve)

```
Postman → Kestrel → ManejadorErrores → RateLimiter → FiltroIps
        → ApiKeyMiddleware → Controller → Servicio → ClienteBioStar
        → GestorSesion (login automático + reintento ante 401)
        → HTTPS a BioStar → respuesta validada (Response.code == 0)
        → mapeo JSON tolerante → modelo → JSON limpio → Postman
        └→ Bitácora SQLite: quién, desde dónde, qué pidió, cuándo, cuánto tardó
```

## 6. ¿Por qué "pura y local"?

- **Pura**: sin portal ni login visual → la superficie de ataque mínima.
- **Red local autorizada**: escucha en `0.0.0.0:5090` (IPv4) para que cualquier
  equipo de la LAN pueda usarla, pero el filtro de IPs solo deja pasar las
  direcciones configuradas y las subredes locales habilitadas. Aunque alguien
  abriera el puerto en el firewall, el filtro rechaza a cualquier IP no autorizada.
- **Token obligatorio**: `X-Api-Key` en cada petición protegida; la clave maestra
  se compara en tiempo constante y las claves externas se guardan como hash SHA-256.

---

Sigue: **02-PLAN-DE-DESARROLLO.md** (cómo está hecha y cómo se mantiene) y
**03-PLAN-DE-USO.md** (cómo probarla en Postman y dejarla como servicio).
