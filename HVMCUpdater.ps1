param([switch]$ForceRedownload)

$ErrorActionPreference = 'Stop'

# Force TLS 1.2 for Windows PowerShell 5.1. Older Windows installations can
# otherwise negotiate an outdated protocol and fail against GitHub HTTPS.
try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
} catch {
    # Newer PowerShell/.NET versions can use the system default safely.
}

# Windows PowerShell 5.1 does not always load System.Net.Http before the
# parallel downloader creates HttpClient. Load the assembly explicitly so
# the updater works on normal Windows installations as well as newer PowerShell.
try {
    Add-Type -AssemblyName System.Net.Http -ErrorAction Stop
} catch {
    throw "System.Net.Http kon niet worden geladen: $($_.Exception.Message)"
}

$Repo = 'Bendemen-Studios/HVMC'
$Branch = 'main'
$MinecraftDir = Join-Path $env:APPDATA '.minecraft'
$ModsDir = Join-Path $MinecraftDir 'mods'
$Root = Join-Path $env:LOCALAPPDATA 'Bendemen\HVMC'
$ManifestPath = Join-Path $Root 'content-manifest.json'
$StatePath = Join-Path $Root 'state.json'
$LogPath = Join-Path $Root 'bootstrapper.log'
$McVersion = ''
$FabricLoader = ''
$FabricProfile = ''
$fabricJson = ''

foreach ($dir in @($Root, $MinecraftDir, $MinecraftDir+'\mods', $MinecraftDir+'\config', $MinecraftDir+'\resourcepacks', $MinecraftDir+'\shaderpacks', $MinecraftDir+'\datapacks', $MinecraftDir+'\kubejs', (Join-Path $MinecraftDir 'versions'))) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }

function Log([string]$Message) { Write-Host "[HVMC] $Message"; try { Add-Content -LiteralPath $LogPath -Value (("{0:u} {1}" -f (Get-Date),$Message)) -Encoding UTF8 } catch {} }
function Get-GitHubHeaders { @{ 'User-Agent' = 'HVMC-School-Launcher'; 'Accept' = 'application/vnd.github+json' } }
function ReadJson([string]$Path) { if (-not (Test-Path -LiteralPath $Path)) { return $null }; try { return Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json } catch { return $null } }
function SaveJson($Value,[string]$Path) { $Value | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $Path -Encoding UTF8 }
function Safe([string]$Path) { $p=$Path.Replace('/','\'); if ([IO.Path]::IsPathRooted($p) -or $p.Contains('..')) { throw "Unsafe path: $p" }; return $p }
function Download([string]$Url,[string]$Destination) {
    $parent=Split-Path -Parent $Destination
    New-Item -ItemType Directory -Force -Path $parent | Out-Null
    $tmp="$Destination.download"
    $lastError=$null
    for($attempt=1; $attempt -le 3; $attempt++){
        try {
            Invoke-WebRequest -Uri $Url -OutFile $tmp -Headers (Get-GitHubHeaders) -UseBasicParsing -TimeoutSec 180
            Move-Item -LiteralPath $tmp -Destination $Destination -Force
            return
        } catch {
            $lastError=$_.Exception.Message
            Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
            if($attempt -lt 3){ Start-Sleep -Seconds ([Math]::Min(2*$attempt,5)) }
        }
    }
    throw "Download failed for ${Destination}: $lastError"
}
function DownloadBatch($Files,[int]$BatchSize=6) {
    if($Files.Count -eq 0){ return }

    # GitHub raw downloads can occasionally cancel HttpClient tasks on Windows
    # PowerShell 5.1 (especially when several raw.githubusercontent.com requests
    # are opened at once). Use the proven Invoke-WebRequest downloader here.
    # It has its own retry logic and, most importantly, gives us a deterministic
    # per-file failure instead of a generic TaskCanceledException.
    Log "Downloads worden betrouwbaar uitgevoerd; parallelle netwerkrequests zijn uitgeschakeld."
    foreach($file in @($Files)){
        try {
            Log "Downloaden: $([string]$file.relative)"
            Download ([string]$file.download) ([string]$file.destination)
            if (-not (Test-GitBlobSha ([string]$file.destination) ([string]$file.sha))) {
                Remove-Item -LiteralPath ([string]$file.destination) -Force -ErrorAction SilentlyContinue
                throw "Gedownload bestand komt niet overeen met de Git SHA: $([string]$file.relative)"
            }
            Log "Updated + SHA gecontroleerd: $([string]$file.relative)"
        } catch {
            $baseError = $_.Exception.GetBaseException().Message
            throw "Download failed for $([string]$file.relative): $baseError"
        }
    }
}
function Test-GitBlobSha([string]$FilePath,[string]$ExpectedSha) {
    if (-not (Test-Path -LiteralPath $FilePath)) { return $false }
    try {
        # SHA1.Create() is compatible with Windows PowerShell 5.1.
        $bytes=[IO.File]::ReadAllBytes($FilePath)
        $header=[Text.Encoding]::ASCII.GetBytes("blob $($bytes.Length)`0")
        $all=New-Object byte[] ($header.Length+$bytes.Length)
        [Array]::Copy($header,0,$all,0,$header.Length)
        [Array]::Copy($bytes,0,$all,$header.Length,$bytes.Length)
        $sha1=[Security.Cryptography.SHA1]::Create()
        try { $hash=$sha1.ComputeHash($all) } finally { $sha1.Dispose() }
        $hex=-join ($hash | ForEach-Object { $_.ToString('x2') })
        return $hex -ieq $ExpectedSha
    } catch { return $false }
}
function Get-RemoteContentIndex {
    $releaseUrl='https://accounts.hvmc.nl/v1/launcher/releases/modpack/current'
    $lastError=$null
    for($attempt=1; $attempt -le 3; $attempt++){
        try {
            $releaseResponse=Invoke-WebRequest -Uri $releaseUrl -Headers @{'User-Agent'='HVMC-School-Launcher';'Accept'='application/json'} -UseBasicParsing -TimeoutSec 30
            $approved=$releaseResponse.Content | ConvertFrom-Json
            $sourceRef=[string]$approved.sourceRef
            $minecraftVersion=[string]$approved.minecraftVersion
            $fabricProfile=[string]$approved.fabricProfile
            $contentFolder=[string]$approved.contentFolder
            if([string]::IsNullOrWhiteSpace($contentFolder)){ $contentFolder='26.2' }
            if($contentFolder -notin @('26.2','26.3','experimental')){ throw "Onbekend modpackkanaal: $contentFolder" }
            if($sourceRef -notmatch '^[a-fA-F0-9]{40}$'){ throw 'Goedgekeurde modpackrelease bevat geen geldige commit-SHA.' }
            if([string]::IsNullOrWhiteSpace($minecraftVersion) -or [string]::IsNullOrWhiteSpace($fabricProfile)){ throw 'Goedgekeurde modpackrelease mist Minecraft/Fabric metadata.' }
            if($fabricProfile -notmatch ('-' + [regex]::Escape($minecraftVersion) + '$')){ throw 'Fabric-profiel komt niet overeen met de Minecraft-versie.' }

            $indexUrl="https://raw.githubusercontent.com/$Repo/$sourceRef/content-index.json"
            $response=Invoke-WebRequest -Uri $indexUrl -Headers @{'User-Agent'='HVMC-School-Launcher'} -UseBasicParsing -TimeoutSec 30
            $index=$response.Content | ConvertFrom-Json
            if($null -eq $index.files -or @($index.files).Count -eq 0){ throw 'GitHub content-index.json bevat geen bestanden.' }

            $channelPrefix="content/$contentFolder/"
            $files=@($index.files | Where-Object { ([string]$_.path).StartsWith($channelPrefix,[StringComparison]::OrdinalIgnoreCase) } | ForEach-Object {
                $sourcePath=[string]$_.path
                $relative=$sourcePath.Substring($channelPrefix.Length)
                if([string]::IsNullOrWhiteSpace($relative) -or $relative.Contains('..') -or [IO.Path]::IsPathRooted($relative)){ throw "Onveilig content-index pad: $sourcePath" }
                if([string]$_.sha -notmatch '^[a-fA-F0-9]{40}$'){ throw "Ongeldige Git SHA in content-index: $sourcePath" }
                [pscustomobject]@{
                    path="content/$relative"
                    sourcePath=$sourcePath
                    sha=[string]$_.sha
                    download="https://raw.githubusercontent.com/$Repo/$sourceRef/$sourcePath"
                }
            })
            if($files.Count -eq 0){ throw "Het goedgekeurde contentkanaal $contentFolder bevat geen bestanden." }

            $profilePath="content/$contentFolder/versions/$fabricProfile/$fabricProfile.json"
            $indexedProfile=[bool]($files | Where-Object { $_.sourcePath -eq $profilePath })
            $profileUrl=$null
            if(-not $indexedProfile){
                $loaderMatch=[regex]::Match($fabricProfile,'^fabric-loader-(.+)-'+[regex]::Escape($minecraftVersion)+'$')
                if(-not $loaderMatch.Success){ throw "Fabric-profiel heeft een ongeldige naam: $fabricProfile" }
                $loaderVersion=$loaderMatch.Groups[1].Value
                $profileUrl="https://meta.fabricmc.net/v2/versions/loader/$minecraftVersion/$loaderVersion/profile/json"
                Log "Fabric-profiel wordt opgehaald via Fabric Meta: Minecraft $minecraftVersion / Loader $loaderVersion."
            }

            return [pscustomobject]@{
                TreeSha=("$([string]$index.treeSha):$contentFolder")
                Files=$files
                Version=[string]$approved.version
                SourceRef=$sourceRef
                MinecraftVersion=$minecraftVersion
                FabricProfile=$fabricProfile
                ProfileUrl=$profileUrl
                ContentFolder=$contentFolder
            }
        } catch {
            $lastError=$_.Exception.Message
            if($attempt -lt 3){ Start-Sleep -Seconds ([Math]::Min(2*$attempt,5)) }
        }
    }
    throw "Goedgekeurde GitHub-modpackrelease kon niet worden geladen: $lastError"
}

function Test-GitHubOfflineError($Exception) {
    $e = $Exception
    while ($null -ne $e) {
        if ($e -is [System.Net.WebException]) {
            $response = $e.Response
            if ($null -eq $response) { return $true }
            try {
                $status = [int]$response.StatusCode
                return ($status -eq 408 -or $status -eq 429 -or $status -ge 500)
            } catch {
                return $true
            }
        }
        if ($e -is [System.TimeoutException]) { return $true }
        $e = $e.InnerException
    }
    return $false
}

try {
    Log 'HVMC School Launcher updater gestart.'
    Log 'HVMC zoekt de centraal goedgekeurde modpackrelease op.'

    $state=ReadJson $StatePath
    if($ForceRedownload){
        Log 'Handmatige herdownload aangevraagd. Bestaande HVMC-manifest wordt genegeerd.'
        $state=$null
        $oldManifest=$null
    }
    $installedVersion=if($state){[string]$state.installedVersion}else{''}
    $oldManifest=ReadJson $ManifestPath
    $oldEntries=@{}
    if($oldManifest -and $oldManifest.files){foreach($entry in @($oldManifest.files)){$oldEntries[[string]$entry.path]=[string]$entry.sha}}

    # First compare the Git tree SHA. If the remote content tree has not changed
    # since the last successful sync, skip the expensive recursive tree/hash pass.
    $remoteIndex=Get-RemoteContentIndex
    $remoteVersion=[string]$remoteIndex.Version
    $McVersion=[string]$remoteIndex.MinecraftVersion
    $FabricProfile=[string]$remoteIndex.FabricProfile
    $FabricLoader=([regex]::Match($FabricProfile, '^fabric-loader-(.+)-' + [regex]::Escape($McVersion) + '$')).Groups[1].Value
    if([string]::IsNullOrWhiteSpace($FabricLoader)){throw 'Fabric-loader-versie kon niet uit het goedgekeurde profiel worden gelezen.'}
    $fabricJson=Join-Path $MinecraftDir "versions\$FabricProfile\$FabricProfile.json"
    $remoteTreeSha=[string]$remoteIndex.TreeSha
    Log "Goedgekeurde modpack: $remoteVersion / kanaal $($remoteIndex.ContentFolder) / Minecraft $McVersion / Fabric $FabricLoader"
    $remoteFiles=@($remoteIndex.Files)
    if($remoteFiles.Count -eq 0){throw 'Geen HVMC content gevonden in content/. Upload de volledige Fabric-runtime onder content/ voordat deze launcher wordt gebruikt.'}

    # From this point onward we have a valid GitHub content index. If GitHub
    # disappears during the actual sync, do NOT allow Minecraft to start with
    # partially updated content.
    $syncStarted = $true

    $missingLocal=@($oldEntries.Keys | Where-Object {
        -not (Test-Path -LiteralPath (Join-Path $MinecraftDir (Safe $_)))
    })
    # Reuse the fast path only while the last full local integrity scan is
    # recent. A matching remote tree does not prove that local files are intact.
    $lastIntegrityCheck = [DateTime]::MinValue
    if ($state -and $state.lastIntegrityCheck) {
        try { $lastIntegrityCheck = [DateTime]::Parse([string]$state.lastIntegrityCheck).ToUniversalTime() } catch {}
    }
    $integrityCheckDue = ((Get-Date).ToUniversalTime() - $lastIntegrityCheck).TotalHours -ge 24
    $fastPath=(
        -not $integrityCheckDue -and
        -not [string]::IsNullOrWhiteSpace([string]$state.remoteTreeSha) -and
        [string]$state.contentFolder -eq [string]$remoteIndex.ContentFolder -and
        [string]$state.remoteTreeSha -eq $remoteTreeSha -and
        $oldEntries.Count -gt 0 -and
        $missingLocal.Count -eq 0 -and
        (Test-Path -LiteralPath $fabricJson)
    )

    if($fastPath){
        Log "Geen contentwijzigingen gevonden. Snelle sync: bestaande HVMC-content wordt hergebruikt."
        SaveJson ([pscustomobject]@{
            installedVersion=$remoteVersion
            minecraftVersion=$McVersion
            fabricProfile=$FabricProfile
            contentFolder=$remoteIndex.ContentFolder
            remoteTreeSha=$remoteTreeSha
            lastIntegrityCheck=[string]$state.lastIntegrityCheck
            updated=(Get-Date).ToUniversalTime().ToString('o')
        }) $StatePath
        Log "HVMC content synchronisatie overgeslagen; alles is al actueel."
        exit 0
    }

    Log "Nieuwe of gewijzigde HVMC-content gevonden. Bestanden controleren..."
    $newManifest=@{}
    $downloadQueue=@()

    foreach($file in $remoteFiles){
        $relative=Safe ([string]$file.path).Substring(8)
        $destination=Join-Path $MinecraftDir $relative
        $expectedSha=[string]$file.sha

        # Verify the actual local bytes during each scheduled integrity scan.
        # The old manifest records what was installed; it is not proof that the
        # file has not since been modified or corrupted.
        if(-not(Test-Path -LiteralPath $destination) -or -not(Test-GitBlobSha $destination $expectedSha)){
            $downloadQueue += [pscustomobject]@{path=[string]$file.path;relative=$relative;destination=$destination;download=[string]$file.download;sha=$expectedSha}
        }
        $newManifest[$relative]=$expectedSha
    }

    if($downloadQueue.Count -gt 0){
        Log "Te downloaden bestanden: $($downloadQueue.Count)."
        DownloadBatch $downloadQueue 6
    } else {
        Log "Alle bestaande bestanden komen overeen met de HVMC-manifestgegevens."
    }

    # The Fabric profile may be supplied by the HVMC index (older releases)
    # or by the official Fabric Meta API (new releases such as Minecraft 26.3).
    if (-not (Test-Path -LiteralPath $fabricJson)) {
        if ([string]::IsNullOrWhiteSpace([string]$remoteIndex.ProfileUrl)) {
            throw "Fabric-profiel ontbreekt en er is geen officiële download-URL beschikbaar: $FabricProfile"
        }
        $profileDirectory = Split-Path -Parent $fabricJson
        New-Item -ItemType Directory -Force -Path $profileDirectory | Out-Null
        $profileTemp = "$fabricJson.download"
        try {
            Log "Officieel Fabric-profiel downloaden: $FabricProfile"
            Invoke-WebRequest -Uri ([string]$remoteIndex.ProfileUrl) -OutFile $profileTemp -Headers (Get-GitHubHeaders) -UseBasicParsing -TimeoutSec 60
            $profile = Get-Content -LiteralPath $profileTemp -Raw | ConvertFrom-Json
            if ([string]$profile.id -ne $FabricProfile) { throw "Fabric Meta retourneerde een onverwacht profiel-ID: $([string]$profile.id)" }
            if ([string]$profile.inheritsFrom -ne $McVersion) { throw "Fabric-profiel hoort bij Minecraft $([string]$profile.inheritsFrom), niet bij $McVersion." }
            if ([string]::IsNullOrWhiteSpace([string]$profile.mainClass)) { throw 'Fabric-profiel bevat geen mainClass.' }
            if ($null -eq $profile.libraries -or @($profile.libraries).Count -eq 0) { throw 'Fabric-profiel bevat geen libraries.' }
            Move-Item -LiteralPath $profileTemp -Destination $fabricJson -Force
            Log "Officieel Fabric-profiel gevalideerd en geïnstalleerd: $FabricProfile"
        } catch {
            Remove-Item -LiteralPath $profileTemp -Force -ErrorAction SilentlyContinue
            throw "Fabric-profiel kon niet worden gedownload of gevalideerd: $($_.Exception.GetBaseException().Message)"
        }
    }

    foreach($oldPath in @($oldEntries.Keys)){if(-not $newManifest.ContainsKey($oldPath)){$obsolete=Join-Path $MinecraftDir (Safe $oldPath);if(Test-Path -LiteralPath $obsolete){Remove-Item -LiteralPath $obsolete -Force}}}
    $manifestFiles=foreach($key in ($newManifest.Keys|Sort-Object)){[pscustomobject]@{path=$key;sha=$newManifest[$key]}}
    SaveJson ([pscustomobject]@{version=$remoteVersion;files=@($manifestFiles);updated=(Get-Date).ToUniversalTime().ToString('o')}) $ManifestPath
    SaveJson ([pscustomobject]@{installedVersion=$remoteVersion;minecraftVersion=$McVersion;fabricProfile=$FabricProfile;contentFolder=$remoteIndex.ContentFolder;remoteTreeSha=$remoteTreeSha;lastIntegrityCheck=(Get-Date).ToUniversalTime().ToString('o');updated=(Get-Date).ToUniversalTime().ToString('o')}) $StatePath

    if(-not(Test-Path -LiteralPath $fabricJson)){
        throw "Gebundelde Fabric-installatie ontbreekt: content/versions/$FabricProfile/$FabricProfile.json"
    }
    Log "Gebundelde Fabric $FabricLoader voor Minecraft $McVersion is aanwezig."

    Log "HVMC content + gebundelde Fabric-runtime synchronisatie voltooid."
    exit 0
} catch {
    Log "Updater mislukt: $($_.Exception.Message)"
    if(-not $syncStarted -and (Test-GitHubOfflineError $_.Exception)){
        Log 'GitHub is tijdelijk niet bereikbaar. Bestaande lokale HVMC-content mag worden gebruikt.'
        exit 2
    }
    exit 1
} finally {Log 'HVMC updater afgerond.'}
)
                if (-not $loaderMatch.Success) { throw "Fabric-profiel heeft een ongeldige naam: $fabricProfile" }
                $loaderVersion = $loaderMatch.Groups[1].Value
                $profileUrl = "https://meta.fabricmc.net/v2/versions/loader/$minecraftVersion/$loaderVersion/profile/json"
                Log "Fabric-profiel staat niet in de HVMC-index; officieel profiel wordt opgehaald via Fabric Meta: Minecraft $minecraftVersion / Loader $loaderVersion."
            }
            return [pscustomobject]@{
                TreeSha=("$([string]$index.treeSha):$contentFolder")
                Files=$files
                Version=[string]$approved.version
                SourceRef=$sourceRef
                MinecraftVersion=$minecraftVersion
                FabricProfile=$fabricProfile
                ProfileUrl=$profileUrl
                ContentFolder=$contentFolder
            }
        } catch {
            $lastError=$_.Exception.Message
            if($attempt -lt 3){Start-Sleep -Seconds ([Math]::Min(2*$attempt,5))}
        }
    }
    throw "Goedgekeurde GitHub-modpackrelease kon niet worden geladen: $lastError"
}

$syncStarted = $false

function Test-GitHubOfflineError($Exception) {
    $e = $Exception
    while ($null -ne $e) {
        if ($e -is [System.Net.WebException]) {
            $response = $e.Response
            if ($null -eq $response) { return $true }
            try {
                $status = [int]$response.StatusCode
                return ($status -eq 408 -or $status -eq 429 -or $status -ge 500)
            } catch {
                return $true
            }
        }
        if ($e -is [System.TimeoutException]) { return $true }
        $e = $e.InnerException
    }
    return $false
}

try {
    Log 'HVMC School Launcher updater gestart.'
    Log 'HVMC zoekt de centraal goedgekeurde modpackrelease op.'

    $state=ReadJson $StatePath
    if($ForceRedownload){
        Log 'Handmatige herdownload aangevraagd. Bestaande HVMC-manifest wordt genegeerd.'
        $state=$null
        $oldManifest=$null
    }
    $installedVersion=if($state){[string]$state.installedVersion}else{''}
    $oldManifest=ReadJson $ManifestPath
    $oldEntries=@{}
    if($oldManifest -and $oldManifest.files){foreach($entry in @($oldManifest.files)){$oldEntries[[string]$entry.path]=[string]$entry.sha}}

    # First compare the Git tree SHA. If the remote content tree has not changed
    # since the last successful sync, skip the expensive recursive tree/hash pass.
    $remoteIndex=Get-RemoteContentIndex
    $remoteVersion=[string]$remoteIndex.Version
    $McVersion=[string]$remoteIndex.MinecraftVersion
    $FabricProfile=[string]$remoteIndex.FabricProfile
    $FabricLoader=([regex]::Match($FabricProfile, '^fabric-loader-(.+)-' + [regex]::Escape($McVersion) + '$')).Groups[1].Value
    if([string]::IsNullOrWhiteSpace($FabricLoader)){throw 'Fabric-loader-versie kon niet uit het goedgekeurde profiel worden gelezen.'}
    $fabricJson=Join-Path $MinecraftDir "versions\$FabricProfile\$FabricProfile.json"
    $remoteTreeSha=[string]$remoteIndex.TreeSha
    Log "Goedgekeurde modpack: $remoteVersion / kanaal $($remoteIndex.ContentFolder) / Minecraft $McVersion / Fabric $FabricLoader"
    $remoteFiles=@($remoteIndex.Files)
    if($remoteFiles.Count -eq 0){throw 'Geen HVMC content gevonden in content/. Upload de volledige Fabric-runtime onder content/ voordat deze launcher wordt gebruikt.'}

    # From this point onward we have a valid GitHub content index. If GitHub
    # disappears during the actual sync, do NOT allow Minecraft to start with
    # partially updated content.
    $syncStarted = $true

    $missingLocal=@($oldEntries.Keys | Where-Object {
        -not (Test-Path -LiteralPath (Join-Path $MinecraftDir (Safe $_)))
    })
    # Reuse the fast path only while the last full local integrity scan is
    # recent. A matching remote tree does not prove that local files are intact.
    $lastIntegrityCheck = [DateTime]::MinValue
    if ($state -and $state.lastIntegrityCheck) {
        try { $lastIntegrityCheck = [DateTime]::Parse([string]$state.lastIntegrityCheck).ToUniversalTime() } catch {}
    }
    $integrityCheckDue = ((Get-Date).ToUniversalTime() - $lastIntegrityCheck).TotalHours -ge 24
    $fastPath=(
        -not $integrityCheckDue -and
        -not [string]::IsNullOrWhiteSpace([string]$state.remoteTreeSha) -and
        [string]$state.contentFolder -eq [string]$remoteIndex.ContentFolder -and
        [string]$state.remoteTreeSha -eq $remoteTreeSha -and
        $oldEntries.Count -gt 0 -and
        $missingLocal.Count -eq 0 -and
        (Test-Path -LiteralPath $fabricJson)
    )

    if($fastPath){
        Log "Geen contentwijzigingen gevonden. Snelle sync: bestaande HVMC-content wordt hergebruikt."
        SaveJson ([pscustomobject]@{
            installedVersion=$remoteVersion
            minecraftVersion=$McVersion
            fabricProfile=$FabricProfile
            contentFolder=$remoteIndex.ContentFolder
            remoteTreeSha=$remoteTreeSha
            lastIntegrityCheck=[string]$state.lastIntegrityCheck
            updated=(Get-Date).ToUniversalTime().ToString('o')
        }) $StatePath
        Log "HVMC content synchronisatie overgeslagen; alles is al actueel."
        exit 0
    }

    Log "Nieuwe of gewijzigde HVMC-content gevonden. Bestanden controleren..."
    $newManifest=@{}
    $downloadQueue=@()

    foreach($file in $remoteFiles){
        $relative=Safe ([string]$file.path).Substring(8)
        $destination=Join-Path $MinecraftDir $relative
        $expectedSha=[string]$file.sha

        # Verify the actual local bytes during each scheduled integrity scan.
        # The old manifest records what was installed; it is not proof that the
        # file has not since been modified or corrupted.
        if(-not(Test-Path -LiteralPath $destination) -or -not(Test-GitBlobSha $destination $expectedSha)){
            $downloadQueue += [pscustomobject]@{path=[string]$file.path;relative=$relative;destination=$destination;download=[string]$file.download;sha=$expectedSha}
        }
        $newManifest[$relative]=$expectedSha
    }

    if($downloadQueue.Count -gt 0){
        Log "Te downloaden bestanden: $($downloadQueue.Count). Parallelle downloads worden gebruikt."
        DownloadBatch $downloadQueue 6
    } else {
        Log "Alle bestaande bestanden komen overeen met de HVMC-manifestgegevens."
    }

    foreach($oldPath in @($oldEntries.Keys)){if(-not $newManifest.ContainsKey($oldPath)){$obsolete=Join-Path $MinecraftDir (Safe $oldPath);if(Test-Path -LiteralPath $obsolete){Remove-Item -LiteralPath $obsolete -Force}}}
    $manifestFiles=foreach($key in ($newManifest.Keys|Sort-Object)){[pscustomobject]@{path=$key;sha=$newManifest[$key]}}
    SaveJson ([pscustomobject]@{version=$remoteVersion;files=@($manifestFiles);updated=(Get-Date).ToUniversalTime().ToString('o')}) $ManifestPath
    SaveJson ([pscustomobject]@{installedVersion=$remoteVersion;minecraftVersion=$McVersion;fabricProfile=$FabricProfile;contentFolder=$remoteIndex.ContentFolder;remoteTreeSha=$remoteTreeSha;lastIntegrityCheck=(Get-Date).ToUniversalTime().ToString('o');updated=(Get-Date).ToUniversalTime().ToString('o')}) $StatePath

    if(-not(Test-Path -LiteralPath $fabricJson)){
        throw "Gebundelde Fabric-installatie ontbreekt: content/versions/$FabricProfile/$FabricProfile.json"
    }
    Log "Gebundelde Fabric $FabricLoader voor Minecraft $McVersion is aanwezig."

    Log "HVMC content + gebundelde Fabric-runtime synchronisatie voltooid."
    exit 0
} catch {
    Log "Updater mislukt: $($_.Exception.Message)"
    if(-not $syncStarted -and (Test-GitHubOfflineError $_.Exception)){
        Log 'GitHub is tijdelijk niet bereikbaar. Bestaande lokale HVMC-content mag worden gebruikt.'
        exit 2
    }
    exit 1
} finally {Log 'HVMC updater afgerond.'}
