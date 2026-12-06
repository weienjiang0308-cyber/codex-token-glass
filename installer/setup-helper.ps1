[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('StopExisting', 'Configure', 'Start', 'Uninstall')]
    [string]$Action,
    [Parameter(Mandatory = $true)]
    [string]$InstallDir,
    [string]$TaskName = 'Codex Token Glass Watcher',
    [ValidateSet('zh', 'en', 'auto')]
    [string]$Language = 'zh',
    [ValidateRange(0, 100)]
    [int]$GlassTransparency = 80,
    [switch]$EnableAutoStart,
    [switch]$SkipStart
)

$ErrorActionPreference = 'Stop'
$fullDir = [IO.Path]::GetFullPath($InstallDir)
$exePath = Join-Path $fullDir 'CodexStatusbar.exe'
$runRegPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runValueName = 'CodexTokenGlass'
# The program writes its own "Start with Windows" entry under this name.
$appRunValueName = 'CodexStatusbar'

function Remove-AppRunValue {
    # Only an entry that launches this installation is ours to remove.
    try {
        $command = (Get-ItemProperty -Path $runRegPath -Name $appRunValueName -ErrorAction Stop).$appRunValueName
    } catch {
        return
    }
    if ($command -and $command.IndexOf($exePath, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        Remove-ItemProperty -Path $runRegPath -Name $appRunValueName -ErrorAction SilentlyContinue
    }
}

function Set-AppStartupChoice([bool]$Enabled) {
    # Record the choice in the program's own settings. Without this its first launch opts in to
    # "Start with Windows" by itself, which undoes an unticked installer box.
    if (-not (Test-Path -LiteralPath $exePath)) { return }
    $flag = if ($Enabled) { '--install-startup' } else { '--uninstall-startup' }
    try {
        Start-Process -FilePath $exePath -ArgumentList $flag -WindowStyle Hidden -Wait -ErrorAction Stop | Out-Null
    } catch {
    }
}

function Stop-TargetProcess {
    $running = @(Get-Process -Name 'CodexStatusbar' -ErrorAction SilentlyContinue | Where-Object {
        try {
            $_.Path -and ([IO.Path]::GetFullPath($_.Path) -ieq $exePath)
        } catch {
            $false
        }
    })
    if ($running.Count -eq 0) { return }

    if (Test-Path -LiteralPath $exePath) {
        try {
            Start-Process -FilePath $exePath -ArgumentList '--control-exit' -WindowStyle Hidden -Wait -ErrorAction SilentlyContinue | Out-Null
        } catch {
        }
    }

    foreach ($proc in $running) {
        try {
            if (-not $proc.WaitForExit(5000)) {
                Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
                $proc.WaitForExit(3000) | Out-Null
            }
        } catch {
        }
    }
}

function Ensure-DefaultPreferences {
    $homeDir = if ($env:CODEX_HOME) { $env:CODEX_HOME } else { Join-Path ([Environment]::GetFolderPath('UserProfile')) '.codex' }
    $preferencesDir = Join-Path $homeDir 'codex-token-glass'
    New-Item -ItemType Directory -Path $preferencesDir -Force | Out-Null
    $preferencesPath = Join-Path $preferencesDir 'ui.json'
    if (-not (Test-Path -LiteralPath $preferencesPath)) {
        $defaults = [ordered]@{
            language = $Language
            glassTransparency = $GlassTransparency
        }
        [IO.File]::WriteAllText($preferencesPath, ($defaults | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
    }
}

function Register-AutoStartTask {
    try {
        $scheduler = New-Object -ComObject 'Schedule.Service'
        $scheduler.Connect()
        $definition = $scheduler.NewTask(0)
        $definition.RegistrationInfo.Description = 'Codex Token Glass: independent local token monitor.'
        $userSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        $definition.Principal.UserId = $userSid
        $definition.Principal.LogonType = 3
        $definition.Principal.RunLevel = 0
        $definition.Settings.AllowDemandStart = $true
        $definition.Settings.DisallowStartIfOnBatteries = $false
        $definition.Settings.StopIfGoingOnBatteries = $false
        $definition.Settings.ExecutionTimeLimit = 'PT0S'
        $definition.Settings.MultipleInstances = 2
        $definition.Settings.RestartCount = 3
        $definition.Settings.RestartInterval = 'PT1M'
        $trigger = $definition.Triggers.Create(9)
        $trigger.UserId = $userSid
        $action = $definition.Actions.Create(0)
        $action.Path = $exePath
        $action.Arguments = '--background'
        $action.WorkingDirectory = $fullDir
        $scheduler.GetFolder('\').RegisterTaskDefinition($TaskName, $definition, 6, $userSid, $null, 3) | Out-Null
        Remove-ItemProperty -Path $runRegPath -Name $runValueName -ErrorAction SilentlyContinue
        return $true
    } catch {
        Set-ItemProperty -Path $runRegPath -Name $runValueName -Value "`"$exePath`" --background" -Force
        return $false
    }
}

function Remove-AutoStartTask {
    try {
        $scheduler = New-Object -ComObject 'Schedule.Service'
        $scheduler.Connect()
        $folder = $scheduler.GetFolder('\')
        $folder.DeleteTask($TaskName, 0)
    } catch {
    }
    Remove-ItemProperty -Path $runRegPath -Name $runValueName -ErrorAction SilentlyContinue
}

function Start-Monitor {
    if (-not (Test-Path -LiteralPath $exePath)) { return }
    try {
        $scheduler = New-Object -ComObject 'Schedule.Service'
        $scheduler.Connect()
        $task = $scheduler.GetFolder('\').GetTask($TaskName)
        if ($task) {
            $task.Run($null) | Out-Null
            return
        }
    } catch {
    }
    Start-Process -FilePath $exePath -ArgumentList '--background' -WorkingDirectory $fullDir -WindowStyle Hidden
}

switch ($Action) {
    'StopExisting' {
        Stop-TargetProcess
    }
    'Configure' {
        Ensure-DefaultPreferences
        if ($EnableAutoStart) {
            Register-AutoStartTask | Out-Null
            Set-AppStartupChoice $true
        } else {
            Remove-AutoStartTask
            Set-AppStartupChoice $false
            Remove-AppRunValue
        }
        if (-not $SkipStart) {
            Start-Monitor
        }
    }
    'Start' {
        Start-Monitor
    }
    'Uninstall' {
        Stop-TargetProcess
        Remove-AutoStartTask
        Remove-AppRunValue
    }
}
