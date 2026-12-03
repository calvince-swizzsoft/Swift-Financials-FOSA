[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'artifacts\iis'),
    [string]$MSBuildPath
)

$ErrorActionPreference = 'Stop'

if (-not $MSBuildPath) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) {
        throw 'Visual Studio Installer was not found. Supply -MSBuildPath.'
    }
    $MSBuildPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' |
        Select-Object -First 1
}
if (-not $MSBuildPath -or -not (Test-Path -LiteralPath $MSBuildPath -PathType Leaf)) {
    throw 'MSBuild was not found. Install the Visual Studio ASP.NET and web development workload or supply -MSBuildPath.'
}
$MSBuildPath = (Resolve-Path -LiteralPath $MSBuildPath).Path
$solutionDirectory = $PSScriptRoot.TrimEnd('\', '/') + '/'

$outputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$releaseName = 'iis-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff')
$releasePath = Join-Path $outputPath $releaseName
New-Item -ItemType Directory -Path $outputPath -Force | Out-Null
New-Item -ItemType Directory -Path $releasePath | Out-Null

foreach ($application in @('SwiftFinancials.TransportApi', 'WebApplication1')) {
    $project = Join-Path $PSScriptRoot "$application\$application.csproj"
    $publishPath = Join-Path $releasePath $application
    & $MSBuildPath $project '/nologo' '/v:minimal' '/restore' '/p:RestorePackagesConfig=true' "/p:SolutionDir=$solutionDirectory" '/p:Configuration=Release' '/p:Platform=AnyCPU' `
        '/p:DeployOnBuild=true' '/p:DeployTarget=WebPublish' '/p:WebPublishMethod=FileSystem' "/p:PublishUrl=$publishPath"
    if ($LASTEXITCODE -ne 0) {
        throw "Release publish failed for $application (MSBuild exit $LASTEXITCODE)."
    }

    $assembly = Join-Path $publishPath "bin\$application.dll"
    $globalApplication = Join-Path $publishPath 'Global.asax'
    $webConfig = Join-Path $publishPath 'Web.config'
    if (-not (Test-Path -LiteralPath $assembly -PathType Leaf) -or
        -not (Test-Path -LiteralPath $globalApplication -PathType Leaf) -or
        -not (Test-Path -LiteralPath $webConfig -PathType Leaf)) {
        throw "The published $application folder is incomplete."
    }

    if ($application -eq 'WebApplication1') {
        # This package updates an existing IIS application and keeps its server configuration.
        Remove-Item -LiteralPath $webConfig
    } else {
        $landingPage = Join-Path $publishPath 'index.html'
        if (-not (Test-Path -LiteralPath $landingPage -PathType Leaf)) {
            throw 'The Transport API landing page is missing from the publish output.'
        }
        [xml]$config = Get-Content -Raw -LiteralPath $webConfig
        # Connection settings, credentials and the branch belong to the destination installation.
        foreach ($node in @($config.SelectNodes('/configuration/connectionStrings | /configuration/appSettings/add[@key="TransportKeyId" or @key="TransportSecret" or @key="TransportBranchId"]'))) {
            [void]$node.ParentNode.RemoveChild($node)
        }
        $config.Save($webConfig)
    }

    # EF uses the host Web.config. The class-library config can carry build-machine connection strings.
    $dataConfig = Join-Path $publishPath 'bin\Infrastructure.Data.MainBoundedContext.dll.config'
    if (Test-Path -LiteralPath $dataConfig -PathType Leaf) {
        [xml]$config = Get-Content -Raw -LiteralPath $dataConfig
        foreach ($node in @($config.SelectNodes('/configuration/connectionStrings'))) {
            [void]$node.ParentNode.RemoveChild($node)
        }
        $config.Save($dataConfig)
    }
}

foreach ($application in @('SwiftFinancials.TransportApi', 'WebApplication1')) {
    $publishPath = Join-Path $releasePath $application
    $archivePath = Join-Path $releasePath "$application.zip"
    Compress-Archive -Path (Join-Path $publishPath '*') -DestinationPath $archivePath
    Write-Host "IIS package: $archivePath"
}
