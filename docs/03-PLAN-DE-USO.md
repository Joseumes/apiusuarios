# 03 — PLAN DE USO
### ApiBioStarPura — uso de la API y seguridad (Postman y clientes JSON)

Este documento explica **cómo usar la API** desde Postman u otro cliente HTTP. No incluye instalación ni configuración de servidor.

---

## 1. Antes de empezar

Necesitas dos cosas:

| Dato | Dónde está | Para qué sirve |
|---|---|---|
| **URL de la API** | `http://<IP-del-servidor>:5090` (ej. `http://172.17.0.100:5090`) | Direccion al que apuntas en Postman |
| **Clave maestra** | `appsettings.json`, campo `Seguridad:ApiKey` | Se envía en la cabecera `X-Api-Key` de casi todas las peticiones |

**Tu clave maestra actual:**

```
8d5c_yxGDAWviFXGe_uoB1zsJWUCmvmQOyAJhUIkESg
```

---

## 2. Seguridad

Toda petición a un endpoint protegido debe llevar esta cabecera:

```
X-Api-Key: 8d5c_yxGDAWviFXGe_uoB1zsJWUCmvmQOyAJhUIkESg
```

El único endpoint público es `GET /api/v1/salud` (no necesita clave).

| Tipo de clave | Qué puede hacer | Cómo se obtiene |
|---|---|---|
| **Maestra** | Todo (usuarios, eventos, config, claves externas) | En `appsettings.json` |
| **Externa de lectura** | Solo GET (consultar usuarios, eventos, dispositivos) | `POST /api/v1/claves` con la maestra |
| **Externa de escritura** | GET + POST/PUT/DELETE (crear/editar/borrar usuarios) | `POST /api/v1/claves` con la maestra |

### Errores de seguridad

| Código | Motivo | Qué hacer |
|---|---|---|
| 401 | Falta `X-Api-Key` o es incorrecta | Revisar que la cabecera esté bien escrita y sea la clave correcta |
| 403 | La clave externa no tiene permiso para esa operación | Usar la clave maestra o crear una externa con el alcance adecuado |

---

## 3. Cómo usar Postman

1. Importá la colección: `postman\ApiBioStarPura.postman_collection.json`.
2. En **Variables de la colección**, agregá:
   - `base`: `http://172.17.0.100:5090` (cambiar por la IP real del servidor)
   - `claveMaestra`: `8d5c_yxGDAWviFXGe_uoB1zsJWUCmvmQOyAJhUIkESg`
3. En cada petición protegida, agregá el header:
   - **Key:** `X-Api-Key`
   - **Value:** `{{claveMaestra}}`
4. Para peticiones con body, usar pestaña **Body** → `raw` → tipo `JSON`.

---

## 4. La foto en base64 (para altas y actualizaciones)

La foto debe enviarse como texto Base64 dentro del campo `fotoBase64`.

**Generarla en PowerShell:**
```powershell
[Convert]::ToBase64String(
  [IO.File]::ReadAllBytes("C:\fotos\juan.jpg")
) | Set-Clipboard
```

**En el JSON:**
```json
"fotoBase64": "/9j/4AAQSkZJRgABAQAAAQABAAD..."
```

También acepta el prefijo `data:image/jpeg;base64,` (la API lo ignora automáticamente).

---

## 5. Endpoints y ejemplos de JSON

### 5.1 Salud (público, sin clave)

```
GET {{base}}/api/v1/salud
```

Respuesta ejemplo:
```json
{
  "estado": "arriba",
  "api": "ApiBioStarPura",
  "maquina": "WIN-13B29NDQMDM",
  "horaLocalServidor": "2026-11-05 08:39:36",
  "biostar": {
    "url": "https://172.17.0.100",
    "redAlcanzable": true,
    "sesionEstablecida": false
  }
}
```

---

### 5.2 Usuarios

#### Listar personas (lectura)
```
GET {{base}}/api/v1/usuarios?texto=&desplazamiento=0&limite=50
```

#### Obtener una persona por id (lectura)
```
GET {{base}}/api/v1/usuarios/25
```

#### Validar foto sin crear nada (lectura)
```
POST {{base}}/api/v1/usuarios/validar-foto
```
Body raw:
```json
{
  "fotoBase64": "/9j/4AAQSkZJRgABAQAAAQABAAD..."
}
```

#### Alta de persona con foto (escritura)
```
POST {{base}}/api/v1/usuarios
```
Body mínimo:
```json
{
  "nombre": "Juan Perez",
  "email": "juan.perez@empresa.com",
  "fotoBase64": "/9j/4AAQSkZJRgABAQAAAQABAAD..."
}
```

Body completo con horario:
```json
{
  "id": "",
  "nombre": "Juan Perez",
  "email": "juan.perez@empresa.com",
  "telefono": "5551234",
  "grupoUsuarioId": "1",
  "fechaInicio": "2026-11-04",
  "fechaExpiracion": "2037-12-31",
  "fotoBase64": "/9j/4AAQSkZJRgABAQAAAQABAAD...",
  "horaEntrada": "08:00",
  "horaSalida": "17:00",
  "dias": [1, 2, 3, 4, 5],
  "sabadoEntrada": "08:00",
  "sabadoSalida": "12:00"
}
```

> Los campos `horaEntrada`, `horaSalida`, `dias`, `sabadoEntrada` y `sabadoSalida` son opcionales. Si se envían, se crea el turno en BioStar. Si se omiten, la persona se da de alta sin horario de puertas.

#### Actualizar persona (escritura) — solo lo que cambia
```
PUT {{base}}/api/v1/usuarios/25
```
Body ejemplo:
```json
{
  "nombre": "Juan Perez R.",
  "deshabilitado": true,
  "fechaExpiracion": "2037-12-31",
  "fotoBase64": "/9j/4AAQSkZJRgABAQAAAQABAAD..."
}
```
> Campos no enviados quedan intactos. Si se envía `fotoBase64`, se re-enrola el rostro en BioStar.

#### Eliminar persona (escritura)
```
DELETE {{base}}/api/v1/usuarios/25
```
No lleva body.

---

### 5.3 Dispositivos (terminales)

```
GET {{base}}/api/v1/dispositivos
```

Respuesta ejemplo:
```json
[
  {
    "id": "1",
    "nombre": "BioStation 3 Entrada",
    "tipoId": 3,
    "tipoNombre": "BioStation 3",
    "estado": "Conectado",
    "soportaRostroDesdeImagen": true
  }
]
```

---

### 5.4 Eventos (marcaciones y asistencia)

#### Buscar eventos en un rango (lectura)
```
GET {{base}}/api/v1/eventos?desde=2026-11-04&hasta=2026-11-04&usuarioId=&limite=500
```

#### Resumen de hoy de una persona (lectura)
```
GET {{base}}/api/v1/eventos/hoy/25
```

#### Resumen día por día (máximo 62 días) (lectura)
```
GET {{base}}/api/v1/eventos/resumen?usuarioId=25&desde=2026-11-01&hasta=2026-11-30
```

#### Reporte general de toda la plantilla (lectura)
```
GET {{base}}/api/v1/eventos/reporte?desde=2026-11-01&hasta=2026-11-30&texto=&limite=5000
```

#### Exportar a CSV (lectura, descarga archivo)
```
GET {{base}}/api/v1/eventos/exportar-csv?desde=2026-11-01&hasta=2026-11-30
```
El archivo descargado tiene formato CSV con punto y coma (`;`) y está listo para abrir en Excel.

---

### 5.5 Configuración de BioStar (solo clave maestra)

#### Ver configuración actual
```
GET {{base}}/api/v1/config/biostar
```

#### Cambiar servidor u otros parámetros (solo los campos que cambian)
```
PUT {{base}}/api/v1/config/biostar
```
Body ejemplo:
```json
{
  "password": "NuevaContrasena",
  "timeoutSegundos": 30
}
```

---

### 5.6 Claves externas (solo clave maestra)

#### Listar claves externas
```
GET {{base}}/api/v1/claves
```

#### Crear una nueva clave externa
```
POST {{base}}/api/v1/claves
```
Body:
```json
{
  "nombre": "checador-web",
  "permiteLectura": true,
  "permiteEscritura": false
}
```
> El valor del campo `clave` (secreto) se devuelve **una sola vez** en la respuesta. Copialo en ese momento.

#### Revocar una clave externa
```
DELETE {{base}}/api/v1/claves/3
```

---

## 6. Errores típicos

| HTTP | Motivo | Qué hacer |
|---|---|---|
| 401 | Falta `X-Api-Key` o es incorrecta | Pegar la clave correcta en la cabecera |
| 403 | Clave externa sin permiso para esa operación | Usar la clave maestra |
| 400 | Dato inválido (nombre, foto, correo, horario) | Leer `detail` y corregir el `campo` indicado |
| 404 | Persona o clave inexistente | Revisar el id en la URL |
| 429 | Demasiadas peticiones por minuto (límite 120/min) | Esperar un minuto o reducir la frecuencia |
| 502/504 | BioStar no respondió o rechazó la petición | Servidor apagado, IP incorrecta, certificado o credenciales de BioStar |

Todas las respuestas de error tienen este formato:
```json
{
  "type": "about:blank",
  "title": "Solicitud invalida",
  "status": 400,
  "detail": "El campo fotoBase64 es obligatorio.",
  "campo": "fotoBase64"
}
```

---

## 7. Ejemplos de uso diario

| Situación | Endpoint | JSON clave |
|---|---|---|
| Dar de alta a un empleado nuevo con foto | `POST /api/v1/usuarios` | `nombre`, `email`, `fotoBase64` |
| Deshabilitar a un empleado | `PUT /api/v1/usuarios/{id}` | `{ "deshabilitado": true }` |
| Ver quién entró hoy | `GET /api/v1/eventos/hoy/{id}` | — |
| Reporte mensual de toda la planta | `GET /api/v1/eventos/reporte?desde=...&hasta=...` | — |
| Descargar marcaciones en Excel | `GET /api/v1/eventos/exportar-csv?...` | — |
| Crear una clave para otro programa (solo lectura) | `POST /api/v1/claves` | `{ "nombre": "nómina", "permiteLectura": true, "permiteEscritura": false }` |

---

> **Nota de red:** La API escucha en `0.0.0.0:5090`. Desde cualquier equipo de la misma red local podés usar `http://<IP-del-servidor>:5090/...`. No hace falta configurar IP por IP; la protección es el token `X-Api-Key`. No expongas el puerto 5090 a Internet; úsalo solo dentro de la red local de confianza.

---

## 8. Conectividad desde redes 192.168.x y solución de problemas

Si desde otra máquina de la red **no podés acceder** a la API (por ejemplo, desde una PC con IP `192.168.x.x`), lo más probable es que el **firewall de Windows del servidor** esté bloqueando el puerto 5090 desde esa subnet.

La API ya está configurada para aceptar cualquier IP de red local (`PermitirRedLocal: true`), por lo que no hace falta agregar IPs una por una. Lo que hace falta es abrir el puerto en el servidor.

### Pasos en el servidor (donde está BioStar y la API)

1. **Ejecutá como Administrador** el script incluido:
   ```
   scripts\abrir-puerto-5090.ps1
   ```
   Esto crea reglas de firewall para los perfiles Privado, Público y Domain, permitiendo TCP 5090 desde `LocalSubnet` (toda la LAN, incluido `192.168.x`).

2. **Verificá que la API esté escuchando en todas las IP:**
   ```powershell
   Get-NetTCPConnection -LocalPort 5090 -State Listen | Select-Object LocalAddress, LocalPort, State
   ```
   Debería mostrar `0.0.0.0:5090` (escucha en todas las interfaces).

3. **Probá desde el servidor mismo:**
   ```powershell
   Invoke-RestMethod http://172.17.0.100:5090/api/v1/salud
   Invoke-RestMethod http://<IP-192.168.x-del-servidor>:5090/api/v1/salud
   ```

4. **Probá desde otra máquina de la red 192.168.x:**
   ```powershell
   Invoke-RestMethod http://172.17.0.100:5090/api/v1/salud
   # o usando la IP 192.168 del servidor si tiene una en esa subnet
   Invoke-RestMethod http://192.168.x.x:5090/api/v1/salud
   ```

### Si sigue sin funcionar

Ejecutá el diagnóstico incluido en el servidor:
```
scripts\diagnosticar-red.ps1
```
Este script te dirá:
- Qué interfaces de red tiene el servidor (si tiene IP `192.168.x` o solo `172.17.x`).
- Si el puerto 5090 está escuchando.
- Si existen reglas de firewall para el puerto 5090.
- Si responde desde localhost, desde `172.17.0.100` y si hay interfaces `192.168.x`.

> **Importante:** Si el servidor **no tiene ninguna interfaz con IP `192.168.x`** (solo tiene `172.17.0.x`), entonces desde una máquina en red `192.168.x` no llegará directamente a menos que haya un router/enrutador entre ambas redes que sepa cómo llegar a `172.17.0.100`. En ese caso, el problema es de enrutamiento de red, no de la API.

---

## 9. Acceso remoto seguro desde AWS (OpenVPN + Microsoft Authenticator)

Si necesitás conectarte a la API desde **AWS** (nube) sin exponer el puerto 5090 a Internet, la forma recomendada es:

1. **AWS Client VPN** (basado en OpenVPN) para que los usuarios remotos se conecten con **MFA de Microsoft Authenticator** vía Microsoft Entra ID (Azure AD).
2. **Site-to-Site VPN** entre tu UniFi local y AWS, para que el tráfico de AWS llegue al servidor BioStar (`172.17.0.100:5090`) de forma cifrada y privada.

La protección de la API sigue siendo el token `X-Api-Key`. La VPN y la MFA solo controlan **quién puede llegar a la red local**; una vez dentro, sigue haciendo falta la clave de la API.

Para el paso a paso completo (Microsoft Entra ID + AWS Client VPN + reglas de firewall + pruebas), consultá el documento dedicado:

📄 **[04-PLAN-DE-VPN-AWS-MFA.md](docs/04-PLAN-DE-VPN-AWS-MFA.md)**

---

> **Nota de red:** La API escucha en `0.0.0.0:5090`. Desde cualquier equipo de la misma red local podés usar `http://<IP-del-servidor>:5090/...`. No hace falta configurar IP por IP; la protección es el token `X-Api-Key`. No expongas el puerto 5090 a Internet; úsalo solo dentro de la red local de confianza o a través de la VPN.
