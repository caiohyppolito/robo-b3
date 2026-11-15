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
      3. leva os segredos do user-secrets para C:\RoboB3\ambiente.cmd, com ACL restrita;
      4. registra três tarefas agendadas do Windows.

    O que ele NÃO faz, de propósito: não liga ordens (isso é ROBOB3_ORDERS, e é decisão sua), não muda
    limite de risco, não destrava o robô. O robô nasce travado e continua assim.

.PARAMETER Quando
    AoLogon  (padrão) — as tarefas sobem quando você faz login. Sobrevive ao fechamento do terminal e do
                        agente, não sobrevive a logoff. Não pede senha. Funciona com LocalDB.
    AoIniciar         — as tarefas sobem com o Windows, sem login. Pede sua senha para guardar na tarefa.
                        ATENÇÃO: não funciona com LocalDB (ver a checagem abaixo).

.PARAMETER Raiz
    Pasta de instalação. Padrão: C:\RoboB3

.PARAMETER SomenteConfig
    Republica, regenera o ambiente.cmd e os wrappers, e NÃO toca no registro das tarefas. É o caminho para
    trocar um segredo ou atualizar o binário depois de instalado — e, como só registrar tarefa exige
    elevação, este modo roda num PowerShell comum. Depois dele, reinicie as tarefas:
        Get-ScheduledTask -TaskName RoboB3-* | Restart-ScheduledTask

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
    [string]$TerminalMt5 = 'C:\Program Files\MetaTrader 5\terminal64.exe',
    [switch]$Remover,
    [switch]$SomenteConfig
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

# Só mexer no registro de tarefas exige elevação. Publicar, gerar o ambiente e escrever os wrappers,
# não — e exigir elevação para trocar um segredo só empurra quem administra para o caminho errado.
if (-not $SomenteConfig -and -not (Test-Administrador)) {
    throw 'Rode este script num PowerShell aberto como Administrador: registrar tarefa do Windows exige elevação. Para só trocar segredo ou atualizar o binário, use -SomenteConfig num PowerShell comum.'
}

if ($Remover) {
    foreach ($nome in $tarefas.Keys) {
        if (Get-ScheduledTask -TaskName $nome -ErrorAction SilentlyContinue) {
            Unregister-ScheduledTask -TaskName $nome -Confirm:$false
            Write-Host "Tarefa $nome removida."
        }
    }
    # O arquivo de ambiente guarda segredos: sai junto. Log não guarda segredo e fica.
    $ambienteRemover = Join-Path $Raiz 'ambiente.cmd'
    if (Test-Path $ambienteRemover) {
        Remove-Item $ambienteRemover -Force
        Write-Host 'ambiente.cmd apagado (continha segredos).'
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

# ---------------------------------------------------------------------------
# Segredos.
#
# O user-secrets é por usuário e o ASP.NET Core só o lê em Development. Publicado
# em Release o app roda em Production e não vê nada disso — foi exatamente o que
# derrubou a API e o conector na primeira subida, em 15/11/2026: a API morreu por
# Auth:SigningKey ausente e o conector por ROBOB3_GATEWAY_TOKEN ausente, ambos
# presentes no user-secrets e invisíveis para a tarefa.
#
# A saída NÃO é baixar o ambiente para Development (isso ligaria conveniências de
# desenvolvimento em algo que vai operar) nem versionar os valores. É levá-los a um
# .cmd fora do repositório, com ACL para quem instalou e para o SYSTEM, carregado
# por cada processo antes de subir. A proteção é a mesma do user-secrets, que também
# é texto puro no perfil do usuário — não é melhor nem pior, só alcançável pela tarefa.
#
# O token do conector sai do MESMO valor de Mt5Gateway:Token: uma fonte só, para API e
# conector não divergirem e o robô não levar 401 no meio do pregão.
# ---------------------------------------------------------------------------
function Get-Segredos {
    param([string]$Id)
    $arquivo = Join-Path $env:APPDATA "Microsoft\UserSecrets\$Id\secrets.json"
    $mapa = @{}
    if (Test-Path $arquivo) {
        $json = Get-Content $arquivo -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($propriedade in $json.PSObject.Properties) {
            $mapa[$propriedade.Name] = [string]$propriedade.Value
        }
    }
    return $mapa
}

$segredos = Get-Segredos -Id 'robo-b3-api'
foreach ($par in (Get-Segredos -Id 'robo-b3-workers').GetEnumerator()) {
    if (-not $segredos.ContainsKey($par.Key)) { $segredos[$par.Key] = $par.Value }
}

$exigidos = @('Auth:AdminPasswordHash', 'Auth:SigningKey', 'Mt5Gateway:Token')
$faltando = @($exigidos | Where-Object { [string]::IsNullOrWhiteSpace($segredos[$_]) })
if ($faltando.Count -gt 0) {
    $projeto = Join-Path $repositorio 'src\RoboB3.Api'
    $comandos = ($faltando | ForEach-Object { "  dotnet user-secrets set `"$_`" `"<valor>`" --project `"$projeto`"" }) -join [Environment]::NewLine
    throw @"
Faltam segredos no user-secrets da API: $($faltando -join ', ').
Sem eles a tarefa sobe e morre, então paro antes de publicar. Defina e rode de novo
(os valores ficam no seu perfil, não entram no repositório):
$comandos

Para gerar o hash da senha: dotnet run --project "$projeto" -- hash-password
A chave do JWT precisa de 32 caracteres ou mais.
"@
}

# Valor com caractere que o cmd expande entraria truncado no processo, e o sintoma seria
# um 401 ou um hash que nunca confere. Melhor recusar com o motivo.
foreach ($chave in @($segredos.Keys)) {
    if ($segredos[$chave] -match '[%&<>|^"]') {
        throw "O valor de $chave tem caractere que o cmd interpreta (% & < > | ^ `"). Gere outro valor para esse segredo e rode de novo."
    }
}

$ambiente = Join-Path $Raiz 'ambiente.cmd'
$linhas = [System.Collections.Generic.List[string]]::new()
$linhas.Add('@echo off')
$linhas.Add('rem Gerado por deploy\instalar-servicos.ps1 a partir do user-secrets.')
$linhas.Add('rem CONTEM SEGREDOS: nao versionar, nao copiar para fora desta maquina.')
$linhas.Add('rem Para trocar um valor, use dotnet user-secrets set e rode o instalador de novo.')
foreach ($chave in ($segredos.Keys | Sort-Object)) {
    $linhas.Add("set $($chave -replace ':', '__')=$($segredos[$chave])")
}
$linhas.Add("set ROBOB3_GATEWAY_TOKEN=$($segredos['Mt5Gateway:Token'])")

# Terminal fixo. Esta máquina roda quatro terminais ao mesmo tempo (três do copy-exness e o da
# Clear) e, em 15/11/2026, o conector acordou ligado a uma conta Exness em USD, sem símbolo da B3:
# initialize() sem caminho pega o primeiro que encontra. Com vários abertos, não escolher é sortear.
if (Test-Path $TerminalMt5) {
    $linhas.Add("set ROBOB3_MT5_PATH=$TerminalMt5")
}
$linhas.Add('')
$linhas.Add('rem Envio de ordens: DESLIGADO. Ligar e decisao sua. Para o teste na conta demo,')
$linhas.Add('rem descomente a linha abaixo e reinicie a tarefa RoboB3-Gateway. Mesmo assim o robo')
$linhas.Add('rem continua travado ate voce destravar no painel, e a conta real exige outra decisao.')
$linhas.Add('rem set ROBOB3_ORDERS=demo')
# Apagar antes de escrever: na segunda execução o arquivo já está com a ACL restrita, e um
# Set-Content sobre ele falha. Rotacionar segredo não pode exigir mexer em permissão à mão, então
# devolvemos a permissão a quem está instalando (é o dono do arquivo, logo pode alterar a ACL).
$sidAtual = ([Security.Principal.WindowsIdentity]::GetCurrent()).User.Value
if (Test-Path $ambiente) {
    & icacls $ambiente /grant "*${sidAtual}:(M)" | Out-Null
    Remove-Item $ambiente -Force
}
Set-Content -Path $ambiente -Value $linhas -Encoding ASCII

# ACL: sem herança. Quem instalou altera (é quem rotaciona o segredo); SYSTEM e Administradores
# por SID, para não depender do idioma do Windows. Nada de "Usuários" ou "Todos".
& icacls $ambiente /inheritance:r /grant:r "*${sidAtual}:(M)" /grant:r '*S-1-5-18:(F)' /grant:r '*S-1-5-32-544:(F)' | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Falha ao restringir a ACL de $ambiente. Não deixo segredo com permissão herdada." }
Write-Host "Ambiente gravado em $ambiente (ACL restrita; valores vindos do user-secrets)." -ForegroundColor Green
if (Test-Path $TerminalMt5) {
    Write-Host "Terminal MT5 fixado em $TerminalMt5" -ForegroundColor Green
} else {
    Write-Warning ("Terminal nao encontrado em $TerminalMt5, entao ROBOB3_MT5_PATH nao foi definido e a " +
        'biblioteca vai escolher sozinha entre os terminais abertos. Passe -TerminalMt5 <caminho do terminal64.exe>.')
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
rem Gerado por deploy\instalar-servicos.ps1. O log vai para caminho fixo, nunca para pasta temporaria.
rem chcp 65001: sem isso o log sai com acento quebrado ("Candles di rios"), e log ilegivel
rem no meio de um incidente e quase a mesma coisa que log nenhum.
chcp 65001 > nul
if not exist "$ambiente" (
    echo [%DATE% %TIME%] ambiente.cmd ausente em "$ambiente" - rode deploy\instalar-servicos.ps1 >> "$logs\$chave.log"
    exit /b 1
)
call "$ambiente"
cd /d "$($diretorios[$chave])"
echo [%DATE% %TIME%] subindo $chave >> "$logs\$chave.log"
$($roteiros[$chave]) >> "$logs\$chave.log" 2>&1
echo [%DATE% %TIME%] $chave saiu com codigo %ERRORLEVEL% >> "$logs\$chave.log"
"@ | Set-Content -Path $arquivo -Encoding ASCII
}

if ($SomenteConfig) {
    Write-Host ''
    Write-Host 'Modo -SomenteConfig: nenhuma tarefa foi registrada, alterada ou removida.' -ForegroundColor Cyan
    Write-Host "Aplicação em $app" -ForegroundColor Cyan
    Write-Host "Logs em      $logs" -ForegroundColor Cyan
    Write-Host ''
    Write-Host 'As tarefas só pegam o ambiente e o binário novos quando reiniciarem:' -ForegroundColor Yellow
    Write-Host '  Get-ScheduledTask -TaskName RoboB3-* | Restart-ScheduledTask'
    Write-Host ''
    Write-Host 'O robô continua TRAVADO e o envio de ordens continua desligado.' -ForegroundColor Yellow
    return
}

$gatilho = if ($Quando -eq 'AoIniciar') { New-ScheduledTaskTrigger -AtStartup } else { New-ScheduledTaskTrigger -AtLogOn }
$opcoes = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -StartWhenAvailable -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) `
    -ExecutionTimeLimit ([TimeSpan]::Zero)

if ($Quando -eq 'AoIniciar') {
    $credencial = Get-Credential -Message 'Usuário do Windows que vai rodar as tarefas (precisa de senha para rodar sem login)'
    $usuario = $credencial.UserName
    $senha = $credencial.GetNetworkCredential().Password
    # A tarefa roda como essa conta: sem leitura no ambiente.cmd ela sobe e morre igual.
    & icacls $ambiente /grant:r "$($usuario):(R)" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Não consegui dar leitura de $ambiente para $usuario. Confira o nome da conta." }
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
Write-Host "Ambiente em  $ambiente" -ForegroundColor Cyan
Write-Host ''
Write-Host 'Para subir agora, sem reiniciar:' -ForegroundColor Yellow
foreach ($nome in $tarefas.Keys) { Write-Host "  Start-ScheduledTask -TaskName $nome" }
Write-Host ''
Write-Host 'Confira depois:' -ForegroundColor Yellow
Write-Host '  Get-ScheduledTask -TaskName RoboB3-* | Get-ScheduledTaskInfo'
Write-Host "  Get-Content $logs\workers.log -Tail 40 -Wait"
Write-Host ''
Write-Host 'O robô continua TRAVADO e o envio de ordens continua desligado. Liberar é no painel; ordens' -ForegroundColor Yellow
Write-Host "exigem descomentar a linha ROBOB3_ORDERS em $ambiente e reiniciar a tarefa do conector." -ForegroundColor Yellow
Write-Host 'Nada disso foi mexido aqui.' -ForegroundColor Yellow
