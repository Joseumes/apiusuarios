# ApiBioStarPura

API .NET 8 **pura para red local** para administrar los usuarios (y marcaciones) de un
servidor **BioStar 2**. Sin portal web, sin pantallas: solo endpoints JSON.
Se prueba con Postman (colección incluida).

- Servidor BioStar: `https://172.17.0.100`
- Puerto de la API: `http://<IP-LAN>:5090` (red interna; clientes autorizados con IP y token)
- Producción esperada: instalada como **servicio de Windows** en la máquina de BioStar

## Índice

| Documento | Contenido |
|---|---|
| [docs/01-PLAN-DE-CREACION.md](docs/01-PLAN-DE-CREACION.md) | Por qué existe, cómo funciona y flujo de datos |
| [docs/02-PLAN-DE-DESARROLLO.md](docs/02-PLAN-DE-DESARROLLO.md) | Stack, estructura del código, seguridad y mantenimiento |
| [docs/03-PLAN-DE-USO.md](docs/03-PLAN-DE-USO.md) | Uso en Postman (raw JSON) y servicio de Windows |
| [postman/ApiBioStarPura.postman_collection.json](postman/ApiBioStarPura.postman_collection.json) | Colección lista para importar |

## Arranque rápido

```bat
codigo\scripts\probar-rapido.bat     -- o: cd codigo && dotnet run -c Release
```
Copia la **clave maestra** de la consola (o de `appsettings.json`,
`Seguridad:ApiKey`) y úsala como cabecera `X-Api-Key`.

## Prueba de vida

```
GET http://127.0.0.1:5090/api/v1/salud        (desde el servidor, sin clave)
```

Desde otro equipo de la red, reemplaza `127.0.0.1` por la IP LAN del servidor.
Consulta [docs/03-PLAN-DE-USO.md](docs/03-PLAN-DE-USO.md#6-dejarla-funcionando-siempre-servicio-de-windows)
para autorizar clientes y configurar el firewall.

## Scripts

| Script | Qué hace |
|---|---|
| `scripts\publicar.bat` | Publica en `despliegue\` (self-contained, sin depender de .NET) |
| `scripts\instalar-servicio.bat` | Instala/registra el servicio de Windows `ApiBioStarPura` |
| `scripts\desinstalar-servicio.bat` | Detiene y elimina el servicio |
| `scripts\probar-rapido.bat` | Corre la API en consola para pruebas |

## Seguridad

1. Escucha en `0.0.0.0:5090` para aceptar conexiones IPv4 de la LAN.
2. `Seguridad:PermitirRedLocal` autoriza las subredes IPv4 conectadas directamente; `IpsPermitidas` acepta IPs o rangos IPv4 CIDR para otras redes autorizadas.
3. **Token obligatorio**: cabecera `X-Api-Key` en toda petición protegida (clave maestra o clave externa con hash SHA-256).
4. Límite de 120 peticiones/min por IP.
5. Bitácora de auditoría en `datos-locales.db` (SQLite).
6. Errores uniformes RFC 7807 (`application/problem+json`).

Limita también el firewall de Windows al perfil **Privado** y a las redes
autorizadas; no publiques el puerto 5090 en Internet.

## Módulos

| Módulo | Ruta base |
|---|---|
| Salud | `GET /api/v1/salud` |
| Usuarios | `/api/v1/usuarios` |
| Eventos (marcaciones) | `/api/v1/eventos` |
| Dispositivos | `/api/v1/dispositivos` |
| Config BioStar | `/api/v1/config/biostar` |
| Claves externas | `/api/v1/claves` |
