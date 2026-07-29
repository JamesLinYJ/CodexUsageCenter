# +-------------------------------------------------------------------------
#
#   LiquidGlass.WinUI3 - 双架构 NuGet 构建与消费门禁
#
#   文件:       components/LiquidGlass.WinUI3/scripts/Pack-NuGet.ps1
#
#   日期:       2026年07月29日
#   环境:       Microsoft Windows NT（Build 29634）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
#   作者:       JamesLinYJ
#   协助:       Codex：GPT-5.6 Sol
# --------------------------------------------------------------------------

# 模块职责：从真实 AnyCPU/x64/ARM64 编译产物生成单一 NuGet 包，并在隔离包缓存中
# 通过两个 RID 的 PackageReference 消费应用验证引用、实现和 WinUI 资源选择。

[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [switch]$Offline,
    [switch]$SkipConsumerBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$packageVersion = '0.1.0'
$buildTfm = 'net8.0-windows10.0.22621.0'
$packageTfm = 'net8.0-windows10.0.22621'
$componentRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$componentProject = Join-Path $componentRoot 'src\LiquidGlass.WinUI3\LiquidGlass.WinUI3.csproj'
$packageProject = Join-Path $componentRoot 'pack\LiquidGlass.WinUI3.Package\LiquidGlass.WinUI3.Package.csproj'
$consumerProject = Join-Path $componentRoot 'tests\LiquidGlass.WinUI3.PackageConsumer\LiquidGlass.WinUI3.PackageConsumer.csproj'
$packageOutput = Join-Path $componentRoot 'artifacts\packages'
$nupkgPath = Join-Path $packageOutput "LiquidGlass.WinUI3.$packageVersion.nupkg"
$snupkgPath = Join-Path $packageOutput "LiquidGlass.WinUI3.$packageVersion.snupkg"

function Get-GitValue {
    param([Parameter(Mandatory)][string[]]$Arguments)

    $value = & git -C $componentRoot @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "git $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }

    return ($value -join "`n").Trim()
}

function Invoke-DotNet {
    param([Parameter(Mandatory)][string[]]$Arguments)

    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

function Assert-File {
    param([Parameter(Mandatory)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Required file is missing: $Path"
    }
}

function Open-ZipArchive {
    param([Parameter(Mandatory)][string]$Path)

    return [System.IO.Compression.ZipFile]::OpenRead($Path)
}

function Install-LocalPackageInCache {
    param(
        [Parameter(Mandatory)][string]$PackagePath,
        [Parameter(Mandatory)][string]$PackagesRoot,
        [Parameter(Mandatory)][string]$PackageId,
        [Parameter(Mandatory)][string]$Version
    )

    $normalizedId = $PackageId.ToLowerInvariant()
    $targetRoot = Join-Path $PackagesRoot "$normalizedId\$Version"
    [System.IO.Directory]::CreateDirectory($targetRoot) | Out-Null
    [System.IO.Compression.ZipFile]::ExtractToDirectory($PackagePath, $targetRoot, $true)

    $normalizedPackageName = "$normalizedId.$Version.nupkg"
    [System.IO.File]::Copy($PackagePath, (Join-Path $targetRoot $normalizedPackageName), $true)

    $packageBytes = [System.IO.File]::ReadAllBytes($PackagePath)
    $contentHash = [System.Convert]::ToBase64String(
        [System.Security.Cryptography.SHA512]::HashData($packageBytes)
    )
    [System.IO.File]::WriteAllText(
        (Join-Path $targetRoot "$normalizedPackageName.sha512"),
        $contentHash,
        [System.Text.UTF8Encoding]::new($false)
    )

    $metadata = [ordered]@{
        version = 2
        contentHash = $contentHash
        source = 'local-validation-feed'
    } | ConvertTo-Json
    [System.IO.File]::WriteAllText(
        (Join-Path $targetRoot '.nupkg.metadata'),
        $metadata,
        [System.Text.UTF8Encoding]::new($false)
    )

    Write-Host "$PackageId $Version => installed from the current nupkg into the isolated validation cache"
}

function Get-ZipEntryBytes {
    param(
        [Parameter(Mandatory)][System.IO.Compression.ZipArchive]$Archive,
        [Parameter(Mandatory)][string]$EntryName
    )

    $entry = $Archive.GetEntry($EntryName)
    if ($null -eq $entry) {
        throw "Package entry is missing: $EntryName"
    }

    $entryStream = $entry.Open()
    $memory = [System.IO.MemoryStream]::new()
    try {
        $entryStream.CopyTo($memory)
        return $memory.ToArray()
    }
    finally {
        $memory.Dispose()
        $entryStream.Dispose()
    }
}

function Assert-PeArchitecture {
    param(
        [Parameter(Mandatory)][byte[]]$Bytes,
        [Parameter(Mandatory)][System.Reflection.PortableExecutable.Machine]$ExpectedMachine,
        [Parameter(Mandatory)][string]$Label
    )

    $stream = [System.IO.MemoryStream]::new($Bytes, $false)
    $reader = [System.Reflection.PortableExecutable.PEReader]::new($stream)
    try {
        $headers = $reader.PEHeaders
        if ($headers.CoffHeader.Machine -ne $ExpectedMachine) {
            throw "$Label has PE machine $($headers.CoffHeader.Machine), expected $ExpectedMachine."
        }

        if (($headers.CorHeader.Flags -band [System.Reflection.PortableExecutable.CorFlags]::ILOnly) -eq 0) {
            throw "$Label is not marked IL-only."
        }

        Write-Host "$Label => $($headers.CoffHeader.Machine), $($headers.CorHeader.Flags)"
    }
    finally {
        $reader.Dispose()
        $stream.Dispose()
    }
}

function Assert-PortablePdbPrivacy {
    param(
        [Parameter(Mandatory)][byte[]]$Bytes,
        [Parameter(Mandatory)][string]$Label
    )

    $utf8 = [System.Text.Encoding]::UTF8.GetString($Bytes)
    $utf16 = [System.Text.Encoding]::Unicode.GetString($Bytes)
    $forbiddenFragments = @(
        $componentRoot,
        [System.Environment]::GetFolderPath(
            [System.Environment+SpecialFolder]::UserProfile)
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }

    foreach ($fragment in $forbiddenFragments) {
        if ($utf8.Contains($fragment, [System.StringComparison]::OrdinalIgnoreCase) -or
            $utf16.Contains($fragment, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "$Label contains a private local path fragment."
        }
    }
    foreach ($privatePathPattern in @(
            '(?i)[A-Z]:\\(?:Users|Documents and Settings)\\[^\\]+\\',
            '(?i)/(?:home|Users)/[^/]+/'
        )) {
        if ([System.Text.RegularExpressions.Regex]::IsMatch(
                $utf8,
                $privatePathPattern) -or
            [System.Text.RegularExpressions.Regex]::IsMatch(
                $utf16,
                $privatePathPattern)) {
            throw "$Label contains a private home-directory path."
        }
    }

    $stream = [System.IO.MemoryStream]::new($Bytes, $false)
    $provider = [System.Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream($stream)
    try {
        $metadata = $provider.GetMetadataReader()
        $documentNames = @(foreach ($handle in $metadata.Documents) {
            $document = $metadata.GetDocument($handle)
            $metadata.GetString($document.Name)
        })

        if ($documentNames.Count -eq 0) {
            throw "$Label contains no source documents."
        }

        foreach ($documentName in $documentNames) {
            if (-not $documentName.StartsWith('/_/', [System.StringComparison]::Ordinal)) {
                throw "$Label contains a non-anonymous source document path: $documentName"
            }
        }

        Write-Host "$Label => $($documentNames.Count) anonymous source documents"
    }
    finally {
        $provider.Dispose()
        $stream.Dispose()
    }
}

function Assert-ResourceParity {
    param(
        [Parameter(Mandatory)][string]$X64Path,
        [Parameter(Mandatory)][string]$Arm64Path,
        [Parameter(Mandatory)][string]$Label
    )

    Assert-File $X64Path
    Assert-File $Arm64Path
    $x64Hash = (Get-FileHash -LiteralPath $X64Path -Algorithm SHA256).Hash
    $arm64Hash = (Get-FileHash -LiteralPath $Arm64Path -Algorithm SHA256).Hash
    if ($x64Hash -ne $arm64Hash) {
        throw "$Label differs between x64 and ARM64 builds."
    }

    Write-Host "$Label => architecture-neutral SHA256 $x64Hash"
}

function Assert-ConsumerOutput {
    param(
        [Parameter(Mandatory)][string]$Platform,
        [Parameter(Mandatory)][string]$Rid,
        [Parameter(Mandatory)][System.Reflection.PortableExecutable.Machine]$ExpectedMachine
    )

    $outputRoot = Join-Path $componentRoot "tests\LiquidGlass.WinUI3.PackageConsumer\bin\$Platform\$Configuration\$buildTfm\$Rid"
    $implementationPath = Join-Path $outputRoot 'LiquidGlass.WinUI3.dll'
    $priPath = Join-Path $outputRoot 'LiquidGlass.WinUI3.pri'
    $xamlPath = Join-Path $outputRoot 'LiquidGlass.WinUI3\Themes\Generic.xaml'
    $xbfPath = Join-Path $outputRoot 'LiquidGlass.WinUI3\Themes\Generic.xbf'
    $assetsPath = Join-Path $componentRoot 'tests\LiquidGlass.WinUI3.PackageConsumer\obj\project.assets.json'

    Assert-File $implementationPath
    Assert-File $priPath
    Assert-File $xamlPath
    Assert-File $xbfPath
    Assert-File $assetsPath

    Assert-PeArchitecture ([System.IO.File]::ReadAllBytes($implementationPath)) $ExpectedMachine "$Rid consumer implementation"

    $assets = Get-Content -Raw -LiteralPath $assetsPath
    if (-not $assets.Contains("ref/$packageTfm/LiquidGlass.WinUI3.dll", [System.StringComparison]::Ordinal)) {
        throw "$Rid consumer did not compile against the neutral ref assembly."
    }
    if (-not $assets.Contains("runtimes/$Rid/lib/$packageTfm/LiquidGlass.WinUI3.dll", [System.StringComparison]::Ordinal)) {
        throw "$Rid consumer did not select the RID-specific implementation."
    }
    if (-not $assets.Contains('"type": "package"', [System.StringComparison]::Ordinal)) {
        throw "$Rid consumer assets do not contain package dependencies."
    }

    Write-Host "$Rid PackageReference consumer => implementation and WinUI resources verified"
}

function Assert-ConsumerPublishedResources {
    param(
        [Parameter(Mandatory)][string]$PublishRoot,
        [Parameter(Mandatory)][string]$Rid
    )

    Assert-File (Join-Path $PublishRoot 'LiquidGlass.WinUI3.pri')
    Assert-File (Join-Path $PublishRoot 'LiquidGlass.WinUI3\Themes\Generic.xaml')
    Assert-File (Join-Path $PublishRoot 'LiquidGlass.WinUI3\Themes\Generic.xbf')
    Write-Host "$Rid PackageReference publish => WinUI resources verified"
}

[System.IO.Directory]::CreateDirectory($packageOutput) | Out-Null
if (Test-Path -LiteralPath $nupkgPath) {
    Remove-Item -LiteralPath $nupkgPath -Force
}
if (Test-Path -LiteralPath $snupkgPath) {
    Remove-Item -LiteralPath $snupkgPath -Force
}

$offlineFallbackPackages = Join-Path $env:USERPROFILE '.nuget\packages'
$offlineSource = Join-Path $componentRoot 'artifacts\offline-feed'
[System.IO.Directory]::CreateDirectory($offlineSource) | Out-Null
$restoreMode = if ($Offline) {
    @(
        '--source',
        $offlineSource,
        '-p:NuGetAudit=false',
        ('-p:RestoreFallbackFolders=' + $offlineFallbackPackages)
    )
}
else {
    @()
}

Write-Host 'Restoring component and packaging projects...'
Invoke-DotNet (@('restore', $componentProject, '--locked-mode') + $restoreMode)
Invoke-DotNet (@('restore', $packageProject) + $restoreMode)

Write-Host 'Building the true AnyCPU reference contract...'
Invoke-DotNet @(
    'build', $componentProject,
    '-t:Rebuild',
    '-c', $Configuration,
    '-p:Platform=AnyCPU',
    '-p:PlatformTarget=AnyCPU',
    '-p:Win2DWarnNoPlatform=false',
    '-p:RuntimeIdentifier=',
    '--no-restore'
)

Write-Host 'Building the x64 implementation...'
Invoke-DotNet @(
    'build', $componentProject,
    '-t:Rebuild',
    '-c', $Configuration,
    '-p:Platform=x64',
    '-p:PlatformTarget=x64',
    '-r', 'win-x64',
    '--no-restore'
)

Write-Host 'Building the ARM64 implementation...'
Invoke-DotNet @(
    'build', $componentProject,
    '-t:Rebuild',
    '-c', $Configuration,
    '-p:Platform=ARM64',
    '-p:PlatformTarget=ARM64',
    '-r', 'win-arm64',
    '--no-restore'
)

$neutralRef = Join-Path $componentRoot "src\LiquidGlass.WinUI3\obj\$Configuration\$buildTfm\ref\LiquidGlass.WinUI3.dll"
$x64Root = Join-Path $componentRoot "src\LiquidGlass.WinUI3\bin\x64\$Configuration\$buildTfm\win-x64"
$arm64Root = Join-Path $componentRoot "src\LiquidGlass.WinUI3\bin\ARM64\$Configuration\$buildTfm\win-arm64"

Assert-File $neutralRef
Assert-PeArchitecture ([System.IO.File]::ReadAllBytes($neutralRef)) ([System.Reflection.PortableExecutable.Machine]::I386) 'neutral ref contract'
Assert-PeArchitecture ([System.IO.File]::ReadAllBytes((Join-Path $x64Root 'LiquidGlass.WinUI3.dll'))) ([System.Reflection.PortableExecutable.Machine]::Amd64) 'x64 implementation'
Assert-PeArchitecture ([System.IO.File]::ReadAllBytes((Join-Path $arm64Root 'LiquidGlass.WinUI3.dll'))) ([System.Reflection.PortableExecutable.Machine]::Arm64) 'ARM64 implementation'

Assert-ResourceParity (Join-Path $x64Root 'LiquidGlass.WinUI3.pri') (Join-Path $arm64Root 'LiquidGlass.WinUI3.pri') 'LiquidGlass.WinUI3.pri'
Assert-ResourceParity (Join-Path $x64Root 'LiquidGlass.WinUI3\Themes\Generic.xaml') (Join-Path $arm64Root 'LiquidGlass.WinUI3\Themes\Generic.xaml') 'Generic.xaml'
Assert-ResourceParity (Join-Path $x64Root 'LiquidGlass.WinUI3\Themes\Generic.xbf') (Join-Path $arm64Root 'LiquidGlass.WinUI3\Themes\Generic.xbf') 'Generic.xbf'

Write-Host 'Packing the unified RID-aware NuGet package...'
$repositoryCommit = Get-GitValue @('rev-parse', 'HEAD')
Invoke-DotNet @(
    'pack', $packageProject,
    '-c', $Configuration,
    '--no-restore',
    ('-p:RepositoryCommit=' + $repositoryCommit),
    '-o', $packageOutput
)

Assert-File $nupkgPath
Assert-File $snupkgPath

$expectedPackageEntries = @(
    "ref/$packageTfm/LiquidGlass.WinUI3.dll",
    "ref/$packageTfm/LiquidGlass.WinUI3.xml",
    "runtimes/win-x64/lib/$packageTfm/LiquidGlass.WinUI3.dll",
    "runtimes/win-arm64/lib/$packageTfm/LiquidGlass.WinUI3.dll",
    'buildTransitive/LiquidGlass.WinUI3.targets',
    'buildTransitive/resources/LiquidGlass.WinUI3.pri',
    'buildTransitive/resources/LiquidGlass.WinUI3/Themes/Generic.xaml',
    'buildTransitive/resources/LiquidGlass.WinUI3/Themes/Generic.xbf',
    'README.md',
    'README.zh-CN.md',
    'LICENSE',
    'THIRD-PARTY-NOTICES.md'
)

$packageArchive = Open-ZipArchive $nupkgPath
try {
    $packageEntries = @($packageArchive.Entries | ForEach-Object FullName)
    foreach ($entry in $expectedPackageEntries) {
        if ($entry -notin $packageEntries) {
            throw "NuGet package is missing $entry."
        }
    }
    if ($packageEntries | Where-Object { $_ -like 'lib/*' -or $_ -like '*.pdb' }) {
        throw 'NuGet package contains a fallback lib implementation or PDB.'
    }
    if ($packageEntries | Where-Object {
            $_ -like 'runtimes/*' -and
            $_ -notlike "runtimes/win-x64/lib/$packageTfm/*" -and
            $_ -notlike "runtimes/win-arm64/lib/$packageTfm/*"
        }) {
        throw 'NuGet package contains an unexpected runtime asset path.'
    }

    Assert-PeArchitecture (Get-ZipEntryBytes $packageArchive "ref/$packageTfm/LiquidGlass.WinUI3.dll") ([System.Reflection.PortableExecutable.Machine]::I386) 'packaged neutral ref contract'
    Assert-PeArchitecture (Get-ZipEntryBytes $packageArchive "runtimes/win-x64/lib/$packageTfm/LiquidGlass.WinUI3.dll") ([System.Reflection.PortableExecutable.Machine]::Amd64) 'packaged x64 implementation'
    Assert-PeArchitecture (Get-ZipEntryBytes $packageArchive "runtimes/win-arm64/lib/$packageTfm/LiquidGlass.WinUI3.dll") ([System.Reflection.PortableExecutable.Machine]::Arm64) 'packaged ARM64 implementation'

    $packedNuspec = [System.Text.Encoding]::UTF8.GetString(
        (Get-ZipEntryBytes $packageArchive 'LiquidGlass.WinUI3.nuspec'))
    if (-not $packedNuspec.Contains(
            "commit=`"$repositoryCommit`"",
            [System.StringComparison]::Ordinal)) {
        throw 'NuGet repository metadata does not match the build commit.'
    }
}
finally {
    $packageArchive.Dispose()
}

$symbolArchive = Open-ZipArchive $snupkgPath
try {
    $expectedSymbols = @(
        "runtimes/win-x64/lib/$packageTfm/LiquidGlass.WinUI3.pdb",
        "runtimes/win-arm64/lib/$packageTfm/LiquidGlass.WinUI3.pdb"
    )
    $symbolEntries = @($symbolArchive.Entries | ForEach-Object FullName)
    foreach ($entry in $expectedSymbols) {
        if ($entry -notin $symbolEntries) {
            throw "Symbol package is missing $entry."
        }
        Assert-PortablePdbPrivacy (Get-ZipEntryBytes $symbolArchive $entry) $entry
    }
}
finally {
    $symbolArchive.Dispose()
}

if (-not $SkipConsumerBuild) {
    $packageHash = (Get-FileHash -LiteralPath $nupkgPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $consumerPackages = Join-Path $componentRoot "artifacts\consumer-cache\$packageHash"
    $consumerLockPath = Join-Path (Split-Path -Parent $consumerProject) 'packages.lock.json'
    $consumerLockExisted = Test-Path -LiteralPath $consumerLockPath -PathType Leaf
    $consumerLockBytes = if ($consumerLockExisted) {
        [System.IO.File]::ReadAllBytes($consumerLockPath)
    }
    else {
        $null
    }
    [System.IO.Directory]::CreateDirectory($consumerPackages) | Out-Null
    Install-LocalPackageInCache $nupkgPath $consumerPackages 'LiquidGlass.WinUI3' $packageVersion

    $previousPackages = $env:NUGET_PACKAGES
    $fallbackPackages = if ([string]::IsNullOrWhiteSpace($previousPackages)) {
        Join-Path $env:USERPROFILE '.nuget\packages'
    }
    else {
        $previousPackages
    }

    try {
        $env:NUGET_PACKAGES = $consumerPackages
        foreach ($target in @(
            @{ Platform = 'x64'; Rid = 'win-x64'; Machine = [System.Reflection.PortableExecutable.Machine]::Amd64 },
            @{ Platform = 'ARM64'; Rid = 'win-arm64'; Machine = [System.Reflection.PortableExecutable.Machine]::Arm64 }
        )) {
            Write-Host "Restoring clean $($target.Rid) PackageReference consumer..."
            Invoke-DotNet @(
                'restore', $consumerProject,
                ('-p:Platform=' + $target.Platform),
                '-r', $target.Rid,
                ('-p:LiquidGlassPackageVersion=' + $packageVersion),
                ('-p:RestoreSources=' + $packageOutput),
                ('-p:RestoreFallbackFolders=' + $fallbackPackages),
                '-p:NuGetAudit=false',
                '--packages', $consumerPackages,
                '--force-evaluate'
            )

            Write-Host "Building clean $($target.Rid) PackageReference consumer..."
            Invoke-DotNet @(
                'build', $consumerProject,
                '-t:Rebuild',
                '-c', $Configuration,
                ('-p:Platform=' + $target.Platform),
                '-r', $target.Rid,
                ('-p:LiquidGlassPackageVersion=' + $packageVersion),
                '--no-restore'
            )

            Assert-ConsumerOutput $target.Platform $target.Rid $target.Machine

            $publishRoot = Join-Path $componentRoot "artifacts\package-consumer-publish\$($target.Rid)"
            Write-Host "Publishing clean $($target.Rid) PackageReference consumer..."
            Invoke-DotNet @(
                'publish', $consumerProject,
                '-c', $Configuration,
                ('-p:Platform=' + $target.Platform),
                '-r', $target.Rid,
                ('-p:LiquidGlassPackageVersion=' + $packageVersion),
                '--no-restore',
                '--no-build',
                '-o', $publishRoot
            )
            Assert-ConsumerPublishedResources $publishRoot $target.Rid
        }
    }
    finally {
        $env:NUGET_PACKAGES = $previousPackages
        if ($consumerLockExisted) {
            [System.IO.File]::WriteAllBytes($consumerLockPath, $consumerLockBytes)
        }
        elseif (Test-Path -LiteralPath $consumerLockPath -PathType Leaf) {
            Remove-Item -LiteralPath $consumerLockPath -Force
        }
    }
}

Write-Host "Verified package: $nupkgPath"
Write-Host "Verified symbols: $snupkgPath"
