# ==============================================================================
#  ABRIR PUERTO 5090 EN FIREWALL DE WINDOWS - API BioStar Pura
#  Ejecutar en el SERVIDOR como ADMINISTRADOR
#  Permite acceso desde CUALQUIER red local (incluido 192.168.x)
# ==============================================================================

# Auto-elevacion si no es administrador
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $arguments = "-File `"$PSCommandPath`""
    Start-Process powershell -Verb RunAs -ArgumentList $arguments
    exit
}

Write-Host "==============================================" -ForegroundColor Cyan
Write-Host "  ABRIR PUERTO 5090 - FIREWALL WINDOWS         " -ForegroundColor Cyan
Write-Host "==============================================" -ForegroundColor Cyan
Write-Host ""

# 1. Eliminar reglas antiguas de ApiBioStarPura para evitar conflictos
Write-Host "--- Eliminando reglas antiguas ---" -ForegroundColor Yellow
Get-NetFirewallRule -DisplayName "*ApiBioStar*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule -Confirm:$false -ErrorAction SilentlyContinue
Get-NetFirewallRule -DisplayName "*apibiostarpura*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule -Confirm:$false -ErrorAction SilentlyContinue
Write-Host "  Reglas antiguas eliminadas (si existian)."

# 2. Crear regla para perfil Privado (oficina / LAN)
Write-Host ""
Write-Host "--- Creando regla Perfil Privado ---" -ForegroundColor Yellow
$reglaPrivada = New-NetFirewallRule -DisplayName "ApiBioStarPura - Puerto 5090 Privado" `
    -Direction Inbound -Action Allow -Protocol TCP -LocalPort 5090 `
    -Profile Private -RemoteAddress LocalSubnet `
    -Description "Permite acceso a la API BioStar Pura desde la red local privada (incluido 192.168.x)" -ErrorAction SilentlyContinue
if ($reglaPrivada) { Write-Host "  [OK] Regla Privada creada." -ForegroundColor Green } else { Write-Host "  [ERROR] No se pudo crear la regla Privada." -ForegroundColor Red }

# 3. Crear regla para perfil Público (si la red se detecta como pública)
Write-Host ""
Write-Host "--- Creando regla Perfil Publico ---" -ForegroundColor Yellow
$reglaPublica = New-NetFirewallRule -DisplayName "ApiBioStarPura - Puerto 5090 Publico" `
    -Direction Inbound -Action Allow -Protocol TCP -LocalPort 5090 `
    -Profile Public -RemoteAddress LocalSubnet `
    -Description "Permite acceso a la API BioStar Pura desde red detectada como publica (incluido 192.168.x)" -ErrorAction SilentlyContinue
if ($reglaPublica) { Write-Host "  [OK] Regla Publica creada." -ForegroundColor Green } else { Write-Host "  [ERROR] No se pudo crear la regla Publica." -ForegroundColor Red }

# 4. Crear regla para perfil Domain (si la maquina esta en dominio)
Write-Host ""
Write-Host "--- Creando regla Perfil Domain ---" -ForegroundColor Yellow
$reglaDomain = New-NetFirewallRule -DisplayName "ApiBioStarPura - Puerto 5090 Domain" `
    -Direction Inbound -Action Allow -Protocol TCP -LocalPort 5090 `
    -Profile Domain -RemoteAddress LocalSubnet `
    -Description "Permite acceso a la API BioStar Pura desde dominio (incluido 192.168.x)" -ErrorAction SilentlyContinue
if ($reglaDomain) { Write-Host "  [OK] Regla Domain creada." -ForegroundColor Green } else { Write-Host "  [ERROR] No se pudo crear la regla Domain." -ForegroundColor Red }

# 5. Verificar reglas creadas
Write-Host ""
Write-Host "--- Reglas activas para puerto 5090 ---" -ForegroundColor Yellow
Get-NetFirewallRule -DisplayName "ApiBioStarPura - Puerto 5090 *" | 
    Select-Object DisplayName, Enabled, Direction, Action, Profile, LocalPort, RemoteAddress | 
    Format-Table -AutoSize

Write-Host ""
Write-Host "==============================================" -ForegroundColor Cyan
Write-Host "  Listo. Proba desde otra maquina:             " -ForegroundColor Cyan
Write-Host "    http://172.17.0.100:5090/api/v1/salud     " -ForegroundColor Cyan
Write-Host "    http://<IP-192.168.x>:5090/api/v1/salud    " -ForegroundColor Cyan
Write-Host "==============================================" -ForegroundColor Cyan
