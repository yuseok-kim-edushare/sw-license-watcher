# 06. 기기 암호와 신뢰 경계

공유 `AgentToken`만으로는 PC를 구별하지 못합니다. 전 PC와 회사 Setup이 같은 토큰을 가지도록 설치하기 때문입니다. 기기를 묶는 장치는 PC가 만든 ML-DSA-87 키와, 서버 CA가 그 공개키에 대해 발급한 인증서, 그리고 요청마다 붙는 서명입니다.

알고리즘은 FIPS 204의 ML-DSA-87(NIST Level 5)입니다. 44와 65보다 서명·검증이 느린 것을 코드와 로그가 전제로 둡니다. BouncyCastle 구현은 `SwLicenseWatcher.Crypto`에 있습니다.

---

## 1. 키가 생기는 순서

1. Worker가 `device-identity.bin`이 없으면 키 쌍을 만듭니다. JSON을 DPAPI로 보호해 임시 파일에 쓴 뒤 교체합니다.
2. `LocalIdentityFileAcl.RestrictPrivateKey`가 DACL을 SYSTEM과 Administrators(`SY`, `BA`)만 두려고 합니다. `SetFileSecurity`가 실패하면 파일을 지우고 `InvalidOperationException`을 던집니다. 실패를 무시하고 그 키로 계속 수집하지 않습니다.
3. 같은 디렉터리에 공개키만 `device-public-key`로 내보냅니다. Toast 헬퍼가 사용자 세션에서 이 파일을 읽습니다. `AllowUsersRead`의 반환값은 보지 않습니다. 공개키 파일은 원래 Users 읽기가 목적입니다.
4. 첫 수집에서 서버는 그 공개키의 증명을 확인한 뒤 기기 id를 발급하고 CA 인증서를 만듭니다. 이미 공개키가 저장된 기기 코드는 요청 키가 저장된 키와 같아야 합니다.

CA 개인키는 서버 콘텐츠 루트의 `device-ca.mldsa87.json`과 DB의 `device_ca` 한 행에 같이 있습니다. 파일이 없으면 그 행으로 파일을 다시 씁니다. 둘 다 없을 때만, DB에 닿는 기동에서 키를 한 번 만듭니다. DB가 안 되고 파일도 없으면 새 CA를 만들지 않고, 발급은 닫힌 채로 다시 시도합니다. 파일과 행의 공개키가 다르면 프로세스가 멈춥니다. JSON은 평문이고 DPAPI와 ACL은 없습니다. 이 파일이나 그 행을 읽을 수 있는 계정은 기기 인증서를 발급할 수 있습니다. 기기 인증서와 기기 공개키는 PC 행에 있고, CA 테이블에 다시 복사하지 않습니다. DB 백업을 복원하면 CA와 등록이 같이 돌아옵니다.

증명 페이로드는 UTF-8 문자열 `v1|{deviceId}|{deviceCode}`입니다 (`DeviceProofs.Payload`). 서버가 발급한 일회용 challenge는 아닙니다. 같은 기기 id와 자산코드에 대해 서명은 결정적입니다. 재생을 막는 장치는 이 페이로드의 시각이 아니라, **그 기기 코드에 저장된 공개키만** 이 서명을 만들 수 있다는 점입니다. 키를 빼면 그 기기 코드로 요청을 만들 수 있습니다.

등록 전 기기 코드는 먼저 유효한 증명을 가져온 공개키에 묶입니다. 빈 증명으로는 묶이지 않습니다.

---

## 2. 어느 경로가 증명을 보는가

| 경로 | 검사 |
|---|---|
| 스냅샷, heartbeat | `AuthorizeIngestionAsync`. 저장된 키가 있으면 `AuthorizeStoredKey`. 없으면 `TryAccept` |
| SSE, 제거 요청 조회·소비, 사용자 메시지 소비 | `AuthorizeEnrolledAgentAsync`. 미등록이면 거절. 증명 필수 |
| 업그레이드 인가 | 증명 필수 |
| 관리자 조회·정책·핀 | 기기 증명 없음. `AdminToken` 또는 JWT |
| `GET /health`, `/admin` 정적 파일, Worker ZIP GET | 토큰도 증명도 없음 |

`TryAccept`는 증명이 비어 있으면 `"The device proof is required."`를 반환합니다. 인증서가 본문에 있으면 CA 서명과 device id 일치를 먼저 봅니다. 서명은 인증서의 공개키 또는 요청 공개키로 `MldsaDeviceCrypto.Verify`합니다.

저장된 키와 요청 공개키가 다르면 `"The device public key does not match the registered key."`입니다. 저장된 device id와 요청 id가 둘 다 있는데 다르면 거절합니다.

이 검사는 2026-10-07 심의 당시에는 없었습니다. 심의 문서의 "증명이 비어 있어도 수집이 통과한다"는 그 날짜의 코드 설명입니다. 현재 수집 경로는 그렇지 않습니다.

---

## 3. 토큰과 JWT

| 토큰 | 범위 |
|---|---|
| `AgentToken` | 수집, heartbeat, SSE, 에이전트 제거·메시지, 업그레이드 인가, manifest GET |
| `AdminToken` | 조회, 정책, 위반, 스키마, 제거 승인·지시, 사용자 메시지 발송, 핀, GitHub 가져오기, `/api/design` |
| JWT access token | 관리자 엔드포인트만. 에이전트 경로로는 열리지 않음 |

둘 다 32자 이상이고 서로 달라야 합니다. 레거시 `Security:Token`이 있으면 기동하지 않습니다.

JWT는 `Authority`가 비어 있으면 꺼집니다. 켤 때는 https Authority, Audience, 그리고 `RequiredScope` 또는 `RequiredRole` 중 하나가 필수입니다. 둘 다 비우면 `HasValidJwt`가 실패해 프로세스가 뜨지 않고, `AuthenticateAdminAsync`도 그 경우 거절합니다. MetadataAddress를 주면 그것도 https여야 합니다.

scope와 role 중 **설정한 쪽만** 클레임을 검사합니다. 다른 쪽을 비우는 것은 "둘 중 하나를 요구"하는 현재 규칙입니다. 둘 다 비우는 구성은 기동되지 않습니다. 클레임은 `scp`와 `scope`, role은 `RoleClaimType`(기본 `roles`)과 `roles`를 공백으로 나눈 값에서 찾습니다. 시계 오차 기본은 5분입니다.

`/admin`은 이 토큰을 `sessionStorage`에 둡니다. 쿠키 세션이 아니라서 CSRF로 관리자 API를 호출하는 구조는 아닙니다. 탭을 닫으면 토큰은 사라집니다. IdP 로그인 화면은 없습니다.

---

## 4. Toast 서명

서비스는 Session 0에 있으므로 사용자 바탕화면의 Toast를 직접 띄우지 않습니다. Worker가 제목·본문·시각을 기기 개인키로 서명한 페이로드를 만들고, 사용자 세션의 Toast.exe가 공개키 파일로 검증합니다. 서명이 없거나 `MaxAge`를 넘기면 표시하지 않습니다.

그래서 로컬 사용자가 Toast.exe에 임의의 문자열을 넣어 회사 공지처럼 보이게 하는 경로는, 개인키를 읽지 못하는 한 닫혀 있습니다. 개인키 ACL이 적용된 뒤에는 로컬 관리자와 SYSTEM입니다.

---

## 5. 2026-10-07 심의와 현재 코드

기록은 [`security-review-261007.md`](../security-review-261007.md)와 [`advisories/`](../advisories/)입니다. 공개 GHSA로 제출하지 않았습니다.

| 당시 항목 | 현재 코드 |
|---|---|
| 높음 1. 빈 증명으로 수집·heartbeat | 닫힘. 증명 필수, 저장된 키와 비교 |
| 높음 2. API 비밀과 CA 키가 설치 디렉터리 기본 ACL | **열림.** `Install-ApiServer.ps1`은 ACL을 바꾸지 않음. CA 작성 코드도 ACL·DPAPI 없음 |
| 중간 1. JWT scope·role 없이 audience만으로 관리자 | 닫힘. 둘 다 비우면 기동 실패·인증 실패. Authority와 MetadataAddress는 https만 통과 |
| 낮음 1. 개인키 `SetFileSecurity` 실패를 무시 | 닫힘. 실패 시 파일 삭제 후 예외. 공개키 `AllowUsersRead` 반환값은 여전히 무시 |

설계로 남아 있는 것:

- 공유 `AgentToken`. 높음 1을 닫은 뒤에도 새 기기 등록(증명 있는 첫 키), manifest 조회는 이 토큰으로 가능합니다.
- Worker ZIP GET은 익명입니다. 무결성은 인증이 필요한 manifest의 SHA-256과, 핀이 요구할 때의 Authenticode입니다. ZIP 안에 토큰은 없습니다.
- 제거 승인 코드는 소비 전까지 SQL에 평문입니다. 대시보드 목록은 코드를 반환하지 않습니다. 에이전트가 다시 읽을 수 있어야 하기 때문입니다.
- `/admin` 정적 파일 무인증, LocalSystem 서비스, Dependabot PR의 CI 통과 후 머지.

GitHub 가져오기가 Authenticode 요구를 항상 끈다는 심의 문구는 현재와 다릅니다. 핀의 `RequireAuthenticode`는 `ArtifactUpdatePackageSigner.ShouldSignClient`입니다. 서명 플래그가 꺼져 있으면 false로 저장되고, 클라이언트 서명을 실제로 수행하면 true로 저장됩니다. [07](./07-patch-signing-and-releases.md).

---

## 6. 운영에서 아직 손으로 잠글 것

코드가 하지 않으므로 배포 절차에서 합니다.

1. API 설치 디렉터리, `appsettings.json`, `device-ca.mldsa87.json`은 SYSTEM과 Administrators만 읽게 합니다. 서버에 일반 사용자 로그온을 두지 않습니다.
2. CA 파일을 백업에서 복원할 때는 권한을 다시 확인합니다. DB의 `device_ca` 행과 파일의 공개키가 같아야 프로세스가 뜹니다. 파일만 지워도 행이 있으면 그 행으로 파일을 다시 씁니다.
3. PC의 `appsettings.json`에 `AgentToken`이 있습니다. 로그온 사용자가 그 파일을 읽을 수 있습니다. 토큰 유출은 다른 PC의 등록 키를 위조하지는 못하고, 미등록 코드에 대한 첫 등록과 manifest 조회는 가능합니다.
4. JWT를 쓸 때는 scope 또는 role을 넣습니다. 비우면 어차피 기동하지 않습니다.
