<#
.SYNOPSIS
    Instala a API, os workers e o conector MT5 como tarefas do Windows, para eles sobreviverem ao
    fechamento da sessão.

.DESCRIPTION
    Por que isto existe: enquanto os três processos sobem como filhos de uma sessão de terminal, eles
    morrem com ela — e, em 09/11/2026, o diretório de rascunho da sessão foi apagado no meio do trabalho,
    levando o log junto: a API e o conector morreram sem deixar uma linha de diagnóstico.

    O critério declarado para algum dia ligar a conta real são 30 pregões seguidos no MT5 demo sem
    divergência de conciliação. Um conector que morre em silêncio porque um caminho de log sumiu não
    sustenta esse teste, e a causa raiz não é código de trading: é hospedagem.

    O que o script faz:
      1. publica a API e os workers numa pasta fixa (padrão C:\RoboB3\app);
      2. cria um .cmd por processo que redireciona a saída para C:\RoboB3\logs (caminho fixo, fora de
         qualquer diretório temporário);
      3. registra três tarefas agendadas do Windows.

    O que ele NÃO faz, de propósito: não liga ordens (isso é ROBOB3_ORDERS, e é decisão sua), não muda
    limite de risco, não destrava o robô. O robô nasce travado e continua assim.

.PARAMETER Quando
    AoLogon  (padrão) — as tarefas sobem quando você faz login. Sobrevive ao fechamento do terminal e do
                        agente, não sobrevive a logoff. Não pede senha. Funciona com LocalDB.
    AoIniciar         — as tarefas sobem com o Windows, sem login. Pede sua senha para guardar na tarefa.
                        ATENÇÃO: não funciona com LocalDB (ver a checagem abaixo).

.PARAMETER Raiz
    Pasta de instalação. Padrão: C:\RoboB3

.EXAMPLE
    # Num PowerShell COMO ADMINISTRADOR, na raiz do repositório:
    .\deploy\instalar-servicos.ps1

.EXAMPLE
    .\deploy\instalar-servicos.ps1 -Quando AoIniciar

.NOTES
    Para remover tudo: .\deploy\instalar-servicos.ps1 -Remover
#>
[CmdletBinding()]
param(
    [ValidateSet('AoLogon', 'AoIniciar')]
    [string]$Quando = 'AoLogon',
    [string]$Raiz = 'C:\RoboB3',
    [switch]$Remover
)

$ErrorActionPreference = 'Stop'

$prefixo = 'RoboB3'
$tarefas = @{
    "$prefixo-Api"      = 'api'
    "$prefixo-Workers"  = 'workers'
    "$prefixo-Gateway"  = 'gateway'
}

function Test-Administrador {
    $identidade = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal $identidade).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-Administrador)) {
    throw 'Rode este script num PowerShell aberto como Administrador: registrar tarefa do Windows exige elevação.'
}

if ($Remover) {
    foreach ($nome in $tarefas.Keys) {
        if (Get-ScheduledTask -TaskName $nome -ErrorAction SilentlyContinue) {
            Unregister-ScheduledTask -TaskName $nome -Confirm:$false
            Write-Host "Tarefa $nome removida."
        }
    }
    Write-Host "Pronto. A pasta $Raiz e os logs continuam onde estão."
    return
}

$repositorio = Split-Path -Parent $PSScriptRoot
$app = Join-Path $Raiz 'app'
$logs = Join-Path $Raiz 'logs'
$cmds = Join-Path $Raiz 'cmd'
$gatewayPython = Join-Path $repositorio 'mt5-gateway\.venv\Scripts\python.exe'

if (-not (Test-Path $gatewayPython)) {
    throw "Ambiente do conector não encontrado em $gatewayPython. Crie o venv do mt5-gateway antes (ver mt5-gateway/README.md)."
}

# LocalDB é por usuário: uma tarefa que roda sem login não alcança a instância do seu perfil. Melhor
# recusar agora, com o motivo, do que descobrir no primeiro pregão que o robô subiu e não achou o banco.
if ($Quando -eq 'AoIniciar') {
    $settings = Get-Content (Join-Path $repositorio 'src\RoboB3.Api\appsettings.json') -Raw | ConvertFrom-Json
    $conexao = $settings.ConnectionStrings.RoboB3
    if ($conexao -match 'localdb') {
        throw @'
-Quando AoIniciar não funciona com SQL Server LocalDB: a instância é do seu perfil de usuário e uma
tarefa que sobe sem login não a alcança. Escolha um dos dois:
  - use -Quando AoLogon (padrão), que sobe no seu login e funciona com LocalDB; ou
  - migre para SQL Server Express/Developer (ou o Docker do repositório) e aponte a connection string
    nos user-secrets da API e dos Workers antes de rodar com -Quando AoIniciar.
'@
    }
}

foreach ($pasta in @($Raiz, $app, $logs, $cmds)) {
    New-Item -ItemType Directory -Force -Path $pasta | Out-Null
}

Write-Host 'Publicando a API e os workers...' -ForegroundColor Cyan
dotnet publish (Join-Path $repositorio 'src\RoboB3.Api') -c Release -o (Join-Path $app 'api') --nologo
if ($LASTEXITCODE -ne 0) { throw 'Falha ao publicar a API.' }
dotnet publish (Join-Path $repositorio 'src\RoboB3.Workers') -c Release -o (Join-Path $app 'workers') --nologo
if ($LASTEXITCODE -ne 0) { throw 'Falha ao publicar os workers.' }

# Um .cmd por processo, só para redirecionar a saída a um caminho fixo. Tarefa agendada não captura
# stdout, e sem log em disco uma queda não deixa rastro — foi exatamente o que aconteceu em 09/11/2026.
$roteiros = @{
    'api'     = "`"$(Join-Path $app 'api\RoboB3.Api.exe')`""
    'workers' = "`"$(Join-Path $app 'workers\RoboB3.Workers.exe')`""
    'gateway' = "`"$gatewayPython`" -m gateway"
}
$diretorios = @{
    'api'     = Join-Path $app 'api'
    'workers' = Join-Path $app 'workers'
    'gateway' = Join-Path $repositorio 'mt5-gateway'
}

foreach ($chave in $roteiros.Keys) {
    $arquivo = Join-Path $cmds "$chave.cmd"
    @"
@echo off
rem Gerado por deploy\instalar-servicos.ps1. O log vai para caminho fixo, nunca para pasta temporária.
cd /d "$($diretorios[$chave])"
echo [%DATE% %TIME%] subindo $chave >> "$logs\$chave.log"
$($roteiros[$chave]) >> "$logs\$chave.log" 2>&1
echo [%DATE% %TIME%] $chave saiu com codigo %ERRORLEVEL% >> "$logs\$chave.log"
"@ | Set-Content -Path $arquivo -Encoding ASCII
}

$gatilho = if ($Quando -eq 'AoIniciar') { New-ScheduledTaskTrigger -AtStartup } else { New-ScheduledTaskTrigger -AtLogOn }
$opcoes = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -StartWhenAvailable -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) `
    -ExecutionTimeLimit ([TimeSpan]::Zero)

if ($Quando -eq 'AoIniciar') {
    $credencial = Get-Credential -Message 'Usuário do Windows que vai rodar as tarefas (precisa de senha para rodar sem login)'
    $usuario = $credencial.UserName
    $senha = $credencial.GetNetworkCredential().Password
} else {
    $usuario = "$env:USERDOMAIN\$env:USERNAME"
}

foreach ($item in $tarefas.GetEnumerator()) {
    $nome = $item.Key
    $acao = New-ScheduledTaskAction -Execute (Join-Path $cmds "$($item.Value).cmd")
    if (Get-ScheduledTask -TaskName $nome -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskName $nome -Confirm:$false
    }

    if ($Quando -eq 'AoIniciar') {
        Register-ScheduledTask -TaskName $nome -Action $acao -Trigger $gatilho -Settings $opcoes `
            -User $usuario -Password $senha -RunLevel Highest | Out-Null
    } else {
        $principal = New-ScheduledTaskPrincipal -UserId $usuario -LogonType Interactive -RunLevel Highest
        Register-ScheduledTask -TaskName $nome -Action $acao -Trigger $gatilho -Settings $opcoes `
            -Principal $principal | Out-Null
    }

    Write-Host "Tarefa $nome registrada ($Quando)." -ForegroundColor Green
}

if ($Quando -eq 'AoIniciar') { Remove-Variable senha }

Write-Host ''
Write-Host "Aplicação em $app" -ForegroundColor Cyan
Write-Host "Logs em      $logs" -ForegroundColor Cyan
Write-Host ''
Write-Host 'Para subir agora, sem reiniciar:' -ForegroundColor Yellow
foreach ($nome in $tarefas.Keys) { Write-Host "  Start-ScheduledTask -TaskName $nome" }
Write-Host ''
Write-Host 'Confira depois:' -ForegroundColor Yellow
Write-Host '  Get-ScheduledTask -TaskName RoboB3-* | Get-ScheduledTaskInfo'
Write-Host "  Get-Content $logs\workers.log -Tail 40 -Wait"
Write-Host ''
Write-Host 'O robô continua TRAVADO e o envio de ordens continua desligado. Liberar é no painel; ordens' -ForegroundColor Yellow
Write-Host 'exigem ROBOB3_ORDERS no ambiente do conector. Nada disso foi mexido aqui.' -ForegroundColor Yellow
