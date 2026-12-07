# 04 — PLAN DE VPN AWS + MICROSOFT AUTHENTICATOR
### Acceso remoto seguro a la API BioStar Pura desde AWS con OpenVPN y MFA

Este documento explica cómo conectar **usuarios remotos desde AWS** a la API BioStar Pura que corre en tu servidor local (`172.17.0.100:5090`), usando:

- **AWS Client VPN** (protocolo OpenVPN) para el túnel cifrado.
- **Microsoft Entra ID (Azure AD)** como proveedor de identidades SAML.
- **Microsoft Authenticator** como segundo factor (MFA).
- **Site-to-Site VPN** (opcional pero recomendado) entre tu UniFi local y AWS para que el tráfico llegue a la red local sin exponer puertos a Internet.

---

## 1. Arquitectura

```
Usuario remoto (casa / viaje)
        │
        │ OpenVPN + MFA (Microsoft Authenticator)
        ▼
AWS Client VPN Endpoint  ←── SAML ── Microsoft Entra ID (Azure AD)
        │
        │ (red privada de VPC)
        ▼
Sitio-to-Sitio VPN (IPsec) ←── UniFi Gateway local (186.33.1.82)
        │
        │ (red local 172.17.0.0/16)
        ▼
Servidor BioStar + API (172.17.0.100:5090)
        │
        └─ X-Api-Key obligatorio en cada petición
```

**Flujo de autenticación:**
1. El usuario abre el cliente de AWS Client VPN (o OpenVPN Connect).
2. Se le pide autenticar mediante **SAML** contra Microsoft Entra ID.
3. Entra su usuario y contraseña de Microsoft 365.
4. Microsoft Entra ID solicita el segundo factor: **Microsoft Authenticator** (aprueba la notificación o escribe el código).
5. Si todo es correcto, AWS Client VPN establece el túnel.
6. El usuario ahora tiene una IP interna de la VPC de AWS y puede alcanzar `172.17.0.100:5090` si existe la ruta Site-to-Site.
7. La API sigue exigiendo `X-Api-Key` en cada petición.

---

## 2. Prerrequisitos

| Elemento | Detalle |
|---|---|
| Cuenta de AWS | Con permisos para crear VPC, Client VPN, Security Groups y (opcional) Site-to-Site VPN. |
| Microsoft 365 / Entra ID | Con usuarios creados y **MFA habilitado** (Microsoft Authenticator). |
| UniFi local | Ya tienes `VPNCENTRAL` con IP pública `186.33.1.82`. |
| Servidor local | API corriendo en `172.17.0.100:5090`, clave maestra `8d5c_yxGDAWviFXGe_uoB1zsJWUCmvmQOyAJhUIkESg`. |
| Certificado de servidor | Para AWS Client VPN (puede ser autofirmado para pruebas, importado a AWS Certificate Manager). |

---

## 3. Paso 1: Configurar Microsoft Entra ID (Azure AD) como IdP SAML

AWS Client VPN soporta autenticación SAML 2.0. Vamos a usar Microsoft Entra ID como proveedor de identidades, que es lo que permite usar **Microsoft Authenticator** como MFA.

### 3.1 Registrar la aplicación en Entra ID

1. Inicia sesión en **[Microsoft Entra admin center](https://entra.microsoft.com)** (antes Azure AD).
2. Ve a **Identidad > Aplicaciones > Registros de aplicaciones** → **Nuevo registro**.
   - Nombre: `AWS-Client-VPN`
   - Tipos de cuenta: cuentas de este directorio organizacional únicamente.
   - URI de redireccionamiento: Web → `https://<tu-dominio-aws>.clientvpn.amazonaws.com/...` (puedes dejarlo en blanco inicialmente y completar después con la URL de AWS).
3. Guarda el **ID de cliente (cliente ID)** y el **ID de inquilino (tenant ID)**; los necesitarás en AWS.

### 3.2 Configurar inicio de sesión único (SSO) SAML

1. En la aplicación registrada, ve a **Inicio de sesión único (SSO)** → selecciona **SAML**.
2. Configuración básica de SAML:
   - **Identificador (ID de entidad):** `urn:amazon:webservices:clientvpn`
   - **URL de respuesta (URL de consumo de aserción):** `https://<client-vpn-endpoint-id>.clientvpn.<region>.amazonaws.com/saml` (la obtendrás después de crear el endpoint en AWS; inicialmente puedes poner un valor provisional y editarlo luego).
3. En **Atributos y notificaciones de usuario**, asegúrate de que `user.userprincipalname` (correo) se envíe como `Name ID`.
4. Guarda.

### 3.3 Exportar el metadata XML de SAML

1. En la sección SSO SAML, busca **Certificado de firma (firma de token)** → **Certificado (Base64)** y descárgalo.
2. Descarga también el **XML de metadatos de federación**.
3. Guarda ambos archivos; los subirás a AWS en el siguiente paso.

### 3.4 Habilitar MFA con Microsoft Authenticator

1. En Entra ID, ve a **Protección > Métodos de autenticación > Métodos de autenticación**.
2. Asegúrate de que la aplicación **Microsoft Authenticator** esté habilitada y dirigida a los usuarios o grupos que usarán la VPN.
3. Ve a **Usuarios > Todos los usuarios** → selecciona un usuario → **Métodos de autenticación** → agrega **Aplicación Microsoft Authenticator** si no está.
4. Prueba que el usuario pueda autenticarse con MFA (recibe notificación en el móvil o código OTP).

---

## 4. Paso 2: Crear el endpoint de AWS Client VPN

### 4.1 Crear o identificar la VPC

1. En **AWS Console → VPC → Tus VPC**, identifica la VPC donde estarán tus recursos de AWS.
2. Anota su **CIDR** (ejemplo: `10.0.0.0/16`).
3. Identifica al menos dos subnets en distintas zonas de disponibilidad (AZ) para asociar al endpoint de Client VPN.

### 4.2 Subir el certificado de servidor

AWS Client VPN requiere un certificado de servidor TLS.

1. Ve a **AWS Certificate Manager (ACM)**.
2. Si ya tienes un certificado válido para tu dominio, úsalo.
3. Si es para pruebas, puedes generar un certificado autofirmado e importarlo a ACM, o usar **AWS Private CA**.
4. Anota el **ARN del certificado**.

> Alternativa: en algunas regiones puedes subir el certificado directamente al endpoint de Client VPN sin ACM, pero ACM es la forma recomendada.

### 4.3 Crear el endpoint de Client VPN

1. Ve a **VPC → Clientes VPN → Crear endpoint de cliente VPN**.
2. Configuración:
   - **Nombre:** `VPN-API-BioStar`
   - **Descripción:** Acceso remoto seguro a API BioStar local con MFA Microsoft Authenticator
   - **Tipo de conexión:** `Endpoint de cliente VPN`
   - **CIDR de los clientes:** `10.8.0.0/22` (o cualquier rango privado que no choque con tu red local ni con la VPC).
   - **Certificado de servidor:** selecciona el certificado de ACM importado arriba.
   - **Tipo de autenticación:** elige **Autenticación SAML**.
   - **ID de entidad del proveedor de identidades:** `urn:amazon:webservices:clientvpn`
   - **URL de inicio de sesión del proveedor:** la URL de inicio de sesión SAML de Entra ID.
   - **URL de cierre de sesión del proveedor:** la URL de cierre de sesión de Entra ID (opcional).
   - **Certificado de entidad emisora:** sube el certificado de firma (Base64) descargado de Entra ID.
   - **Metadatos del proveedor de identidades:** sube el archivo XML de metadatos de Entra ID.
3. Crea el endpoint.

### 4.4 Asociar subnets de la VPC

1. En el endpoint creado, ve a la pestaña **Asociaciones**.
2. Asocia las subnets de tu VPC donde quieras que salga el tráfico de los clientes VPN.
3. Esto permite que los usuarios de la VPN entren a la VPC.

### 4.5 Reglas de autorización (ingreso)

1. Ve a la pestaña **Reglas de autorización**.
2. Agrega una regla de ingreso:
   - **Rango de IP de destino:** `172.17.0.0/16` (la red local donde está BioStar).
   - **Acceso:** Permitir.
   - **Descripción:** Acceso a API BioStar local.
3. Si usas Site-to-Site VPN (paso 5), esta regla permite que el tráfico de los usuarios de Client VPN cruce hacia tu red local a través del túnel IPsec.

---

## 5. Paso 3: Conectar AWS VPC a tu red local (Site-to-Site VPN con UniFi)

Para que los usuarios de AWS Client VPN lleguen a `172.17.0.100`, la VPC de AWS debe tener una ruta hacia tu red local.

### Opción A: Site-to-Site IPsec UniFi ↔ AWS (recomendada)

Tu UniFi ya tiene IP pública `186.33.1.82` y soporta Site-to-Site VPN.

**En AWS:**
1. Ve a **VPC → Puertas de enlace privadas virtuales** → Crear puerta de enlace privada virtual.
2. Asóciala a tu VPC.
3. Ve a **VPC → Conexiones VPN** → Crear conexión VPN.
   - Puerta de enlace de destino: la puerta privada virtual creada.
   - Puerta de enlace del cliente: tu IP pública UniFi `186.33.1.82`.
   - Opciones de enrutamiento: Estático.
   - Prefijos IP de la red local: `172.17.0.0/16`.
4. AWS genera dos túneles con IPs internas y claves precompartidas (PSK).
5. Descarga el archivo de configuración (genérico).

**En UniFi Network (interfaz web que ya viste):**
1. Ve a **VPN → Site-to-Site VPN → 3rd Party Gateway**.
2. Crea una nueva regla:
   - Nombre: `AWS-BioStar-VPN`
   - IP del igual: IP pública del túnel 1 de AWS.
   - Clave precompartida: la PSK del túnel 1 de AWS.
   - Subred local: `172.17.0.0/16`
   - Subred remota: `10.0.0.0/16` (CIDR de tu VPC de AWS).
   - IKE/IPsec: según el archivo de AWS (IKEv2, AES256, SHA256, Grupo DH 14).
3. Repite para el Túnel 2 si quieres redundancia.

**En las tablas de rutas de AWS:**
1. Agrega una ruta en la tabla de rutas de las subnets asociadas al Client VPN:
   - Destino: `172.17.0.0/16`
   - Objetivo: la conexión VPN (o la puerta privada virtual).

### Opción B: Sin Site-to-Site (solo instancia bastión en AWS)

Si no quieres configurar Site-to-Site, levanta una **instancia EC2 pequeña en tu VPC** que tenga ruta a tu red local (por ejemplo, mediante otro túnel VPN o porque ya esté en la misma red de alguna forma). Los usuarios de Client VPN se conectarían primero a esa EC2 y desde ahí a `172.17.0.100:5090`.

Esta opción es más engorrosa; se recomienda la Opción A.

---

## 6. Paso 4: Probar la conexión desde el usuario remoto

### 6.1 Descargar el perfil de AWS Client VPN

1. En **AWS Console → VPC → Clientes VPN**, selecciona tu endpoint.
2. Descarga el archivo de configuración `.ovpn`.
3. Entrega ese archivo a cada usuario autorizado.

### 6.2 Conectar desde la computadora del usuario

1. Instala el **cliente de AWS Client VPN** (Windows/macOS) o **OpenVPN Connect**.
2. Importa el perfil `.ovpn`.
3. Conéctate. Se abrirá una ventana del navegador para autenticar con Microsoft Entra ID.
4. El usuario escribe sus credenciales de Microsoft 365.
5. Microsoft Authenticator pide aprobación (notificación o código OTP).
6. Una vez aprobado, el túnel VPN queda establecido y el usuario obtiene una IP `10.8.0.x`.

### 6.3 Probar la API

Desde la computadora del usuario ya conectada a VPN:

```powershell
# Salud (público, sin clave)
Invoke-RestMethod http://172.17.0.100:5090/api/v1/salud

# Usuarios (requiere X-Api-Key)
Invoke-RestMethod http://172.17.0.100:5090/api/v1/usuarios?limite=5 -Headers @{ "X-Api-Key" = "8d5c_yxGDAWviFXGe_uoB1zsJWUCmvmQOyAJhUIkESg" }
```

En Postman:
- URL: `http://172.17.0.100:5090/api/v1/usuarios?limite=5`
- Header: `X-Api-Key: 8d5c_yxGDAWviFXGe_uoB1zsJWUCmvmQOyAJhUIkESg`
- Método: `GET`

Deberías recibir `200 OK` con los datos de los usuarios.

---

## 7. Paso 5: Verificar en el servidor local

En el servidor `172.17.0.100`, mientras un usuario está conectado por VPN:

```powershell
# Ver conexiones activas al puerto 5090
Get-NetTCPConnection -LocalPort 5090 -State Established | Select-Object LocalAddress, LocalPort, RemoteAddress, RemotePort, State | Format-Table -AutoSize
```

Deberías ver una `RemoteAddress` que empiece por `10.8.0.x` (el rango de los clientes VPN) o por la IP de la VPC si el tráfico sale por NAT.

---

## 8. Seguridad y buenas prácticas

| Medida | Detalle |
|---|---|
| **No exponer el puerto 5090 a Internet** | No hagas port forwarding en el router ni uses ngrok. La API solo debe alcanzarse por LAN o VPN. |
| **MFA es para la red, no reemplaza el token** | Microsoft Authenticator permite entrar a la VPN. Dentro de la VPN, la API sigue exigiendo `X-Api-Key`. |
| **Clave maestra segura** | `8d5c_yxGDAWviFXGe_uoB1zsJWUCmvmQOyAJhUIkESg` — compártela solo con administradores. |
| **Claves externas** | Crea claves de lectura/escritura por programa mediante `POST /api/v1/claves` para no compartir la maestra. |
| **Rotación de certificados** | Renueva el certificado de servidor de AWS Client VPN antes de que venza. |
| **Logs** | Habilita logs de flujo de VPC y logs de Client VPN para auditoría. |

---

## 8. Solución de problemas común

| Síntoma | Posible causa | Qué hacer |
|---|---|---|
| No puedo conectar a la VPN | Certificado de servidor inválido o metadata SAML mal configurada | Revisar ACM y el XML de Entra ID |
| Me conecto a la VPN pero no llego a `172.17.0.100` | Falta ruta Site-to-Site o regla de autorización en Client VPN | Verificar reglas de ingreso y tabla de rutas de AWS |
| Llego a la API pero recibo 401 | Falta o está mal el header `X-Api-Key` | Verificar que envíes exactamente la clave maestra |
| Recibo 502/504 | BioStar apagado o inaccesible desde AWS | Verificar que el túnel Site-to-Site esté `up` y que `redAlcanzable` sea `true` en `/api/v1/salud` |

---

## 9. Resumen de credenciales y valores clave

| Elemento | Valor |
|---|---|
| URL de la API | `http://172.17.0.100:5090` |
| Clave maestra | `8d5c_yxGDAWviFXGe_uoB1zsJWUCmvmQOyAJhUIkESg` |
| Subred local BioStar | `172.17.0.0/16` |
| Subred clientes VPN (ejemplo) | `10.8.0.0/22` |
| IP pública UniFi | `186.33.1.82` |
| Proveedor de identidad | Microsoft Entra ID (SAML) |
| Segundo factor | Microsoft Authenticator |

---

> **Nota final:** Una vez configurado, cualquier usuario autorizado en Microsoft Entra ID con MFA podrá conectarse desde cualquier lugar del mundo a la API de BioStar de forma segura, sin exponer puertos a Internet y manteniendo el control de acceso mediante el token `X-Api-Key`.
