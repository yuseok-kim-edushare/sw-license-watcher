# Azure Artifact Signing

이 기능은 아직 작업 중입니다. 기본 플래그는 꺼져 있고, Azure Artifact Signing으로 서명이 실제로 되는지는 회사에서 계정과 인증서 프로필을 확보한 뒤에 확인합니다. 그 확인 전에는 운영에서 켜지 않습니다.

Windows API가 GitHub에서 받은 에이전트 ZIP과 API ZIP의 EXE/DLL을 서명할 때 쓰는 구성입니다. 패치를 적용하는 순서는 [patch-management.ko.md](patch-management.ko.md)에 있습니다.

`Signing:Artifact`가 없거나 `Enabled`, `SignClientPackages`, `SignServerPackages`가 모두 `false`이면 서명하지 않고 API는 그대로 기동합니다. 세 플래그 중 하나라도 `true`인데 Endpoint·계정·프로필·도구 경로가 비어 있거나 Windows가 아닌 호스트이면 기동 시 검증에 실패합니다. `SignClientPackages`와 `SignServerPackages` 기본값은 모두 `false`입니다. 플래그가 꺼져 있으면 서명하지 않고 알림도 보내지 않습니다. 클라이언트·서버 플래그를 `true`로 켰는데 서명이 실패하면 적용/핀 갱신을 중단하고 알림을 보냅니다. 서버 플래그는 아직 켜지 않습니다. Azure에서 서명이 실제로 되는지는 회사에서 Artifact Signing 계정과 인증서 프로필을 확보한 뒤에 확인합니다. 저장소의 서명 테스트는 그 확인과 별개이며 Azure를 호출하지 않습니다.

`signtool`은 가져오기 절차 안에서 패키지를 캐시에 넣고 핀을 저장하기 전에 실행합니다. 관리자 브라우저가 먼저 끊겨도 그 절차는 호스트가 멈출 때까지 핀 저장을 끝냅니다. signtool 자식 프로세스는 API 서비스 계정으로 돕습니다.

Linux API 호스트는 이 서명을 수행하지 못합니다. 에이전트 패키지를 서명하려면 API가 Windows 서비스 또는 IIS여야 합니다.

## Azure에서 준비할 것

1. Artifact Signing 계정과 인증서 프로필을 만듭니다. 인증서는 짧은 기간만 유효하므로 타임스탬프가 필요합니다. 서버는 `http://timestamp.acs.microsoft.com`을 기본으로 씁니다.
2. API 프로세스가 쓰는 ID에 **Artifact Signing Certificate Profile Signer** 역할을 줍니다. Windows 서비스(LocalSystem)는 VM의 관리 ID를 쓸 수 있습니다. IIS는 그 앱 풀 ID가 같은 역할을 가져야 합니다.
3. `signtool`이 로드하는 `Azure.CodeSigning.Dlib.dll`은 그 프로세스의 `DefaultAzureCredential`로 Azure에 접속합니다. 관리 ID를 쓸 수 있으면 추가 비밀은 필요 없습니다. 앱 등록 자격 증명은 서비스 또는 앱 풀 환경 변수로 두거나, 원하면 그 사이트 `appsettings.json`의 `Signing:Artifact`에 둡니다. Windows IIS에서 사이트가 여럿이면 사이트마다 설정 파일이 나뉘므로 `appsettings.json`에 두는 편이 사이트 간 격리에 맞습니다. API는 그 값을 해당 사이트의 signtool 자식 프로세스에만 넣고, 부모 프로세스의 `AZURE_*` 자격 증명은 그 자식에서 비웁니다. 앱 비밀은 `AZURE_TENANT_ID`, `AZURE_CLIENT_ID`, `AZURE_CLIENT_SECRET`(appsettings에서는 `TenantId`, `ClientId`, `ClientSecret`)입니다. 앱 인증서는 같은 테넌트·클라이언트 ID에 `AZURE_CLIENT_CERTIFICATE_PATH`(PEM 또는 PFX, appsettings에서는 `ClientCertificatePath`)를 두고, PFX이면 `AZURE_CLIENT_CERTIFICATE_PASSWORD`(`ClientCertificatePassword`)를 함께 둡니다. 두 방식을 같이 두면 `EnvironmentCredential`은 비밀을 선택합니다. 값은 저장소에 커밋하지 않습니다.

## 서버에 둘 도구

API는 Native AOT라 서명 SDK를 프로세스 안에 넣지 않습니다. 아래를 서버에 두고 경로를 설정합니다.

- x64 `signtool.exe` (Windows SDK)
- x64 `Azure.CodeSigning.Dlib.dll` 및 같은 폴더의 의존 파일 일체(Artifact Signing 클라이언트)
- x64 .NET 8 이상 런타임. Dlib의 대상 프레임워크는 `net8.0`이지만 .NET 8은 지원 종료(EOS)되었고 최신 패키지의 `Azure.CodeSigning.Dlib.runtimeconfig.json`에는 `"rollForward": "Major"`가 기본 포함되어 있어 .NET 11 등 상위 런타임에서 동작합니다. IIS API 호스트에 x64 .NET 11 호스팅 번들이 이미 설치되어 있으면 별도 .NET 8 설치 없이 동작할 수 있으며, `runtimeconfig.json`에 `rollForward`가 빠져 있다면 `"rollForward": "Major"`를 추가합니다. API 자체(Native AOT)에는 런타임이 없어도 서명 도구에는 필요합니다.

## appsettings

```json
"Signing": {
  "Artifact": {
    "Enabled": true,
    "SignClientPackages": true,
    "SignServerPackages": false,
    "Endpoint": "https://eus.codesigning.azure.net/",
    "AccountName": "contoso-signing",
    "CertificateProfileName": "contoso-profile",
    "TimestampUrl": "http://timestamp.acs.microsoft.com",
    "SignToolPath": "C:\\Tools\\Windows Kits\\10\\bin\\10.0.26100.0\\x64\\signtool.exe",
    "DlibPath": "C:\\Tools\\ArtifactSigning\\x64\\Azure.CodeSigning.Dlib.dll",
    "TenantId": "",
    "ClientId": "",
    "ClientSecret": "",
    "ClientCertificatePath": "",
    "ClientCertificatePassword": "",
    "Timeout": "00:10:00"
  }
}
```

`Endpoint`는 계정이 있는 지역의 `https://<region>.codesigning.azure.net/`입니다. `Timeout`은 GitHub 다운로드 제한과 따로 둡니다. 비어 있으면 10분입니다.

`TenantId`, `ClientId`, `ClientSecret`, `ClientCertificatePath`, `ClientCertificatePassword`를 모두 비우면 signtool은 API 프로세스 환경의 `DefaultAzureCredential`을 그대로 씁니다. 하나라도 채우면 API는 그 사이트의 signtool 자식 프로세스에서 `AZURE_TENANT_ID`, `AZURE_CLIENT_ID`, `AZURE_CLIENT_SECRET`, `AZURE_CLIENT_CERTIFICATE_PATH`, `AZURE_CLIENT_CERTIFICATE_PASSWORD`를 이 값으로 다시 씁니다. 부모 프로세스 환경은 바꾸지 않습니다. Windows IIS에서 사이트가 여럿이면 사이트마다 `appsettings.json`이 나뉘므로, 자격 증명을 이 파일에 두는 편이 사이트 간 격리에 맞습니다. 같은 앱 풀의 환경 변수는 그 풀의 사이트가 함께 물려 받습니다. 비밀과 인증서 경로를 같이 두면 `EnvironmentCredential`은 비밀을 선택합니다. PEM이면 `ClientCertificatePassword`는 비웁니다. 자격 증명이 들어 있는 `appsettings.json`과 인증서 파일은 그 사이트 앱 풀 계정만 읽게 ACL을 두고, 저장소에는 커밋하지 않습니다. 서명을 켰는데 이 값 중 일부만 있으면 API는 기동 시 실패합니다. 앱 비밀은 `TenantId`, `ClientId`, `ClientSecret`이 함께 있어야 하고, 앱 인증서는 `TenantId`, `ClientId`, 존재하는 `ClientCertificatePath`가 함께 있어야 합니다.

## 호출

서명이 구성되면 API는 임시 `metadata.json`을 만들고 `signtool`을 실행한 뒤 파일을 지웁니다. 파일 내용은 다음 세 필드입니다.

- `Endpoint`
- `CodeSigningAccountName` (`AccountName`)
- `CertificateProfileName`

실행 형태는 다음과 같습니다.

```text
signtool sign /debug /fd SHA256 /tr http://timestamp.acs.microsoft.com /td SHA256 /dlib <DlibPath> /dmdf <metadata.json> <file>
```

API는 `/debug`를 붙여 실행하고, 실패 시 `signtool`의 `stdout`과 `stderr`를 함께 API 로그(`Warning`)와 오류 메시지에 남깁니다. 패키지의 EXE/DLL마다 호출합니다. 끝난 뒤 WinVerifyTrust로 각 파일이 신뢰되는지 확인합니다. 이미 다른 인증서로 서명된 파일이 와도 이 서명이 그 파일의 서명이 됩니다. 에이전트는 그 뒤 매니페스트 해시와 Authenticode를 확인하고 적용합니다. API 도우미는 `Signed=true`일 때 `Get-AuthenticodeSignature`가 `Valid`인 파일만 교체합니다.

GitHub에서 Worker ZIP과 Packager ZIP을 한 번에 가져온 뒤 클라이언트 서명이 켜져 있으면, 파일을 하나씩 서명합니다. 순서는 두 패키지의 `SwLicenseWatcher.Agent.Worker.exe`, `SwLicenseWatcher.Agent.Watchdog.exe`, `SwLicenseWatcher.Agent.Toast.exe`, `SwLicenseWatcher.Agent.SoftwareRemoval.exe`, Worker ZIP의 남은 EXE/DLL, Setup에 들어가는 실행 파일입니다. 그 다음 회사 주소가 들어간 `SwLicenseWatcher-Setup.exe`를 서명합니다. 스텁과 `Packager.exe`는 서명하지 않고, Packager ZIP은 다시 만들지 않습니다. Worker ZIP만 다시 압축합니다. 기대하는 실행 파일이 없거나 한 패키지 안에 같은 이름이 둘이면 서명하지 않고 두 핀을 바꾸지 않습니다. 서버 패키지는 이 순서를 쓰지 않고, 그 ZIP 안의 EXE/DLL을 차례로 서명합니다.

## 회사 Azure 계정으로 배포하기 전에 확인할 것

서명 주체는 이 저장소나 게시 GitHub 조직이 아니라 **회사가 운영하는 Artifact Signing 계정**입니다. Azure Artifact Signing 계정, 인증서 프로필, 배포 Windows 서버는 모두 같은 회사가 관리해야 합니다. GitHub Release의 PFX 서명은 선택 사항이며, 회사 API가 가져온 ZIP을 아래 절차로 다시 서명할 수 있습니다.

### Azure 및 Entra 준비

1. 회사 테넌트에 Artifact Signing 리소스와 회사 인증서 프로필을 만듭니다. 계정 지역에 맞는 HTTPS endpoint를 기록합니다.
2. API 서비스가 쓰는 ID에 Artifact Signing Certificate Profile Signer 역할을 인증서 프로필 범위에서 부여합니다. Azure VM에서는 시스템/사용자 할당 관리 ID를 권장합니다. IIS에서는 앱 풀 ID, Windows Service에서는 서비스 로그온 계정 또는 VM 관리 ID를 정확히 확인합니다.
3. 관리 ID를 쓸 수 없으면 `DefaultAzureCredential`이 인식하는 앱 등록 자격 증명을 서비스 또는 앱 풀 환경 변수에 두거나, 그 사이트 `appsettings.json`의 `Signing:Artifact`에 둡니다. Windows IIS에서 사이트가 여럿이면 `appsettings.json`에 두는 편이 사이트 간 격리에 맞습니다. API는 appsettings 값을 해당 사이트의 signtool 자식 프로세스에만 적용하고, 부모 환경의 같은 `AZURE_*` 값은 그 자식에서 비웁니다. 앱 비밀과 앱 인증서 중 하나만 둡니다. 둘 다 있으면 `EnvironmentCredential`은 비밀을 선택합니다. 값은 저장소에 커밋하지 않습니다.
   - `AZURE_TENANT_ID` / `TenantId`: 회사 Entra 테넌트 ID
   - `AZURE_CLIENT_ID` / `ClientId`: 앱 등록 또는 사용자 할당 관리 ID 클라이언트 ID
   - `AZURE_CLIENT_SECRET` / `ClientSecret`: 앱 등록 비밀. 관리 ID나 인증서 방식에서는 비워 둡니다.
   - `AZURE_CLIENT_CERTIFICATE_PATH` / `ClientCertificatePath`: 앱 등록 클라이언트 인증서 파일. PEM 또는 PFX. 그 사이트 앱 풀 계정만 읽도록 ACL을 제한합니다.
   - `AZURE_CLIENT_CERTIFICATE_PASSWORD` / `ClientCertificatePassword`: PFX 암호. PEM이면 생략합니다. 클라이언트 비밀과 같은 급의 비밀입니다.
4. 서비스 환경에는 회사의 구독 ID가 아니라 Dlib이 선택할 올바른 Azure tenant/client ID를 넘깁니다. `Endpoint`, `AccountName`, `CertificateProfileName`은 비밀이 아니지만, 운영 파일의 ACL은 서비스 관리자만 읽도록 제한합니다.
5. 필요한 경우 회사 방화벽에서 Artifact Signing endpoint와 RFC 3161 timestamp endpoint의 HTTPS 아웃바운드를 허용합니다. Azure 서비스 태그/FQDN 정책은 회사 네트워크 기준으로 적용합니다.

### 서버 사전 점검

서명 기능을 켜기 전 Windows 서버의 API 서비스 계정으로 다음을 확인합니다.

- x64 `signtool.exe` 경로가 존재하고 실행 가능
- x64 `Azure.CodeSigning.Dlib.dll` 및 같은 폴더의 의존 파일이 존재하고, x64 .NET 8 이상 런타임이 설치되어 있으며 `Azure.CodeSigning.Dlib.runtimeconfig.json`에 `"rollForward": "Major"`가 적용됨
- API 서비스 계정에서 Azure에 인증 가능하고 서명 역할이 유효함
- endpoint가 회사 Artifact Signing 계정의 지역과 일치함
- 프로필이 회사 소유이며 Windows Authenticode용으로 승인됨
- API 서버의 날짜/시간이 올바름

API는 `Enabled`, `SignClientPackages`, `SignServerPackages` 중 하나라도 켜진 구성을 감지하면 기동 시 필수 값, Windows 호스트, HTTPS endpoint, timestamp URL, 도구 파일을 검증합니다. 사이트 자격 증명을 적었다면 `TenantId`, `ClientId`, 그리고 `ClientSecret` 또는 존재하는 `ClientCertificatePath`를 함께 확인합니다. 설정이 부족하면 API는 시작하지 않습니다. Azure RBAC와 실제 서명 권한은 서비스 운영 계정으로 한 번 서명해야 확인할 수 있습니다.

### 수동 회사 서명

Windows에서 회사 계정으로 ZIP 내용을 먼저 서명하려면 ZIP을 임시 폴더에 풀고 `deploy/scripts/Sign-AgentArtifacts.ps1`을 실행합니다. 이 스크립트는 Azure 인증 정보를 직접 받지 않고 Dlib의 `DefaultAzureCredential`을 사용합니다.

```powershell
$env:AZURE_TENANT_ID = '<company-tenant-id>'
$env:AZURE_CLIENT_ID = '<signing-app-client-id>'
# 관리 ID가 아니면 앱 비밀 또는 앱 인증서 중 하나만 서비스 자격 증명 저장소에서 읽어 설정합니다.
# 앱 비밀:
#   $env:AZURE_CLIENT_SECRET = '<from-secret-store>'
# 앱 인증서 (PEM 또는 PFX). PFX이면 암호도 설정합니다. 인증서 파일은 API 서비스 계정만 읽게 둡니다.
#   $env:AZURE_CLIENT_CERTIFICATE_PATH = 'C:\Secrets\signing-app.pfx'
#   $env:AZURE_CLIENT_CERTIFICATE_PASSWORD = '<from-secret-store>'

.\deploy\scripts\Sign-AgentArtifacts.ps1 `
  -ArtifactPath C:\Temp\agent-worker-extracted `
  -Endpoint 'https://eus.codesigning.azure.net/' `
  -AccountName 'company-signing-account' `
  -CertificateProfileName 'company-agent-profile' `
  -SignToolPath 'C:\Tools\Windows Kits\10\bin\10.0.26100.0\x64\signtool.exe' `
  -DlibPath 'C:\Tools\ArtifactSigning\x64\Azure.CodeSigning.Dlib.dll'
```

서명 후 폴더에서 ZIP을 다시 만들고 SHA-256을 다시 계산해 업데이트 pin에 넣습니다. 기존 release SHA-256을 그대로 쓰면 안 됩니다. ZIP 자체를 전달해 Dlib으로 서명하는 것은 지원하지 않습니다. EXE/DLL만 서명한 뒤 `RequireAuthenticode=true`를 설정합니다.

### 배포 인수 기준

- 테스트 PC가 아닌 회사 Azure 계정/프로필로 발급된 서명이 보임
- `signtool verify /pa` 또는 API의 WinVerifyTrust 검사가 모든 EXE/DLL에서 성공함
- 새 ZIP SHA-256이 manifest와 일치함
- Watchdog가 `RequireAuthenticode=true` 패키지를 적용함
- 직원 PC 신뢰 저장소에 회사 코드 서명 체인 정책이 반영됨
- 서비스 계정 외 계정이 Azure 클라이언트 비밀, 클라이언트 인증서 파일과 PFX 암호, 그 값이 들어 있는 사이트 `appsettings.json`, Dlib metadata, 서명 도구 경로의 비밀 파일을 읽지 못함
- Azure 활동 로그에서 서명 요청 주체와 RBAC 범위를 확인함
