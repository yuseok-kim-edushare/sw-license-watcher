[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $ArtifactPath,

    [Parameter(Mandatory = $true)]
    [string] $Endpoint,

    [Parameter(Mandatory = $true)]
    [string] $AccountName,

    [Parameter(Mandatory = $true)]
    [string] $CertificateProfileName,

    [Parameter(Mandatory = $true)]
    [string] $SignToolPath,

    [Parameter(Mandatory = $true)]
    [string] $DlibPath,

    [string] $TimestampUrl = "http://timestamp.acs.microsoft.com"
)

$ErrorActionPreference = "Stop"

function Assert-File([string] $Path, [string] $Name) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "$Name was not found at '$Path'."
    }
    return (Resolve-Path -LiteralPath $Path).Path
}

if (!(Test-Path -LiteralPath $ArtifactPath)) {
    throw "ArtifactPath was not found: '$ArtifactPath'."
}

$endpointUri = $null
if (![Uri]::TryCreate($Endpoint, [UriKind]::Absolute, [ref] $endpointUri) -or $endpointUri.Scheme -ne "https") {
    throw "Endpoint must be an absolute HTTPS URI."
}
$timestampUri = $null
if (![Uri]::TryCreate($TimestampUrl, [UriKind]::Absolute, [ref] $timestampUri) -or $timestampUri.Scheme -notin @("http", "https")) {
    throw "TimestampUrl must be an absolute HTTP or HTTPS URI."
}

$signTool = Assert-File $SignToolPath "signtool.exe"
$dlib = Assert-File $DlibPath "Azure.CodeSigning.Dlib.dll"
$artifact = (Resolve-Path -LiteralPath $ArtifactPath).Path
$metadataPath = Join-Path ([IO.Path]::GetTempPath()) ("slw-signing-{0}.json" -f [Guid]::NewGuid().ToString("N"))

$metadata = [ordered]@{
    Endpoint = $endpointUri.AbsoluteUri
    CodeSigningAccountName = $AccountName.Trim()
    CertificateProfileName = $CertificateProfileName.Trim()
}

if ([string]::IsNullOrWhiteSpace($metadata.CodeSigningAccountName) -or
    [string]::IsNullOrWhiteSpace($metadata.CertificateProfileName)) {
    throw "AccountName and CertificateProfileName are required."
}

try {
    $metadata | ConvertTo-Json -Compress | Set-Content -LiteralPath $metadataPath -Encoding utf8 -NoNewline

    if ((Get-Item -LiteralPath $artifact) -is [IO.DirectoryInfo]) {
        $files = @(Get-ChildItem -LiteralPath $artifact -Recurse -File | Where-Object {
            $_.Extension -in @(".exe", ".dll")
        })
    }
    elseif ([IO.Path]::GetExtension($artifact) -in @(".exe", ".dll")) {
        $files = @(Get-Item -LiteralPath $artifact)
    }
    else {
        throw "ArtifactPath must be a directory, EXE, or DLL. Extract a ZIP before signing, then recreate and re-hash it."
    }

    if ($files.Count -eq 0) {
        throw "No EXE or DLL files were found below '$artifact'."
    }

    Write-Host "Signing $($files.Count) binaries with Azure Artifact Signing."
    foreach ($file in $files) {
        & $signTool sign /fd SHA256 /tr $timestampUri.AbsoluteUri /td SHA256 /dlib $dlib /dmdf $metadataPath $file.FullName
        if ($LASTEXITCODE -ne 0) {
            throw "signtool failed for '$($file.FullName)' with exit code $LASTEXITCODE."
        }

        & $signTool verify /pa /v $file.FullName
        if ($LASTEXITCODE -ne 0) {
            throw "Authenticode verification failed for '$($file.FullName)' with exit code $LASTEXITCODE."
        }
    }

    Write-Host "All binaries are Authenticode trusted."
}
finally {
    if (Test-Path -LiteralPath $metadataPath) {
        Remove-Item -LiteralPath $metadataPath -Force
    }
}
