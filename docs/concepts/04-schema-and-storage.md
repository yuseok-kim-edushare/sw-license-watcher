# 04. 스키마와 저장소

서버가 기억하는 것은 PC, 그 PC의 현재 설치 소프트웨어, 정책, 위반, 두절 알림을 이미 보냈는지, 제거 요청, PC별 라이선스 할당, 구매 수량과 그 시트, Worker 업데이트 핀, 사용자 메시지, 기기 CA 키 한 행입니다. 체크포인트 파일이나 메시지 큐 테이블은 없습니다. 에이전트 쪽 재전송 상태는 PC 로컬 큐입니다.

---

## 1. 엔진은 설정으로 고르고 계약은 같다

`Storage:Provider` 기본값은 `SqlServer`입니다.

| 값 | 바인딩 섹션 | 스키마 |
|---|---|---|
| `SqlServer` (또는 빈 값) | `Storage:SqlServer` | `SchemaName` 기본 `inventory` |
| `MySql` | `Storage:MySql` | 연결 문자열의 database. `SchemaName`은 쓰지 않음 |
| `MariaDB` | 위와 같이 MySQL 경로 | 동일 |
| `PostgreSql` | `Storage:PostgreSql` | `SchemaName` 기본 `inventory`. `CREATE SCHEMA IF NOT EXISTS` |

최소 버전은 MySQL 8.0, MariaDB 10.11, PostgreSQL 14입니다. 시각은 UTC로 저장합니다.

활성 섹션의 연결 문자열은 기동 검증에서 필수입니다. 다른 엔진 섹션에 문자열이 남아 있어도 그 엔진으로는 접속하지 않습니다.

리눅스 API는 SQL Server를 막을 수 있지만, 배포 문서는 MySQL 또는 PostgreSQL을 자연스러운 조합으로 둡니다. Windows Kestrel·IIS는 회사 예시가 SQL Server입니다.

---

## 2. 테이블 이름은 코드 기본값과 회사 예시가 다르다

옵션을 비우면 `StorageColumnDefaults`가 코드 기본 식별자를 채웁니다. 저장소의 `appsettings.json` 예시는 그중 일부를 회사 이름으로 덮어 씁니다.

| 옵션 | 코드 기본 테이블 | `appsettings.json` 예시 |
|---|---|---|
| `PcTable` | `pc_entity` | `company_pc` |
| `InstalledSoftwareTable` | `pc_installed_sw` | `company_pc_installed_sw` |
| `SoftwarePolicyTable` | `software_policy_list` | `company_sw_policy` |
| `SoftwareViolationTable` | `software_violation` | `company_sw_violation` |
| `StaleHeartbeatNotificationTable` | `stale_heartbeat_notification` | `company_stale_heartbeat_notification` |
| `UninstallRequestTable` | `pc_uninstall_request` | `company_pc_uninstall_request` |
| `SoftwareLicenseTable` | `pc_sw_license` | `company_pc_sw_license` |
| `DeviceCaTable` | `device_ca` | `company_device_ca` |
| `SoftwareEntitlementTable` | `software_entitlement` | `company_sw_entitlement` |
| `SoftwareEntitlementPatternTable` | `software_entitlement_pattern` | `company_sw_entitlement_pattern` |
| `SoftwareEntitlementSeatTable` | `software_entitlement_seat` | `company_sw_entitlement_seat` |
| `SoftwareEntitlementSeatPcTable` | `software_entitlement_seat_pc` | `company_sw_entitlement_seat_pc` |
| `WorkerUpdatePinTable` | `worker_update_pin` | `company_worker_update_pin` |
| `UserMessageTable` | `pc_user_message` | 예시 JSON은 이 섹션을 덮지 않음. 기본 이름 유지 |
| `SoftwareRemovalTable` | `pc_software_removal` | 예시 JSON은 이 섹션을 덮지 않음. 기본 이름 유지 |

`pc_installed_sw`에는 `product_key`, `registry_view`, `removal_mode`가 더 있습니다. 제거 명령줄은 저장하지 않습니다. `pc_software_removal`은 PC당 진행 중 요청 하나를 기억하고, 상태는 `pending`, `running`, `succeeded`, `failed`, `cancelled`, `expired`입니다. 대기 만료는 7일입니다.

`worker_update_pin`은 대상 이름마다 한 행입니다. Worker 핀의 대상은 `SwLicenseWatcher.Agent.Worker`이고, 설치 관리자 배포 기준의 대상은 `SwLicenseWatcher.Packager`입니다. 열은 같습니다.

식별자는 영문, 숫자, 밑줄, 길이 128입니다. 그 다음 엔진별 인용 부호로 감쌉니다. 값은 파라미터입니다. 이름을 운영 중에 바꾸면 API는 새 이름만 보고, 옛 테이블을 자동으로 옮기지 않습니다. 바꾸기 전에 데이터를 옮기거나 DDL을 새 이름 기준으로 다시 적용할 계획을 세웁니다.

컬럼도 같은 옵션 객체입니다. 루트 README의 커스터마이징 목록이 자주 바꾸는 키입니다.

---

## 3. DDL은 두 번 적용해도 되게 만든다

`GET /api/schema/sql`이 활성 엔진의 스크립트를 `text/plain`으로 보여 줍니다. 호출자가 SQL 텍스트를 넘겨 실행하는 API는 아닙니다. `POST /api/schema/sql`은 **서버가 만든 그 스크립트**를 관리자 권한으로 적용합니다.

| 엔진 | 없는 테이블 | 없는 컬럼 |
|---|---|---|
| SQL Server | `IF OBJECT_ID` 후 `CREATE` | `IF COL_LENGTH` 후 `ALTER TABLE ... ADD` |
| MySQL / MariaDB | `CREATE TABLE IF NOT EXISTS` | `information_schema` 확인 후 `ADD` |
| PostgreSQL | `CREATE SCHEMA` + `CREATE TABLE IF NOT EXISTS` | `ADD COLUMN IF NOT EXISTS` |

있는 컬럼의 타입을 줄이거나 늘리는 ALTER는 이 적용이 하지 않습니다. `discovery_scope`를 `NVARCHAR(256)`으로 넓히는 구문처럼, 이미 좁은 컬럼이 있는 데이터베이스는 루트 README의 수동 마이그레이션을 따릅니다. 없는 컬럼을 더하는 작업(분류, 두절 알림 테이블, 라이선스 테이블)은 스크립트가 건너뛰지 않고 만듭니다.

적용 시각은 세 가지입니다.

| 설정 | 동작 |
|---|---|
| `Database:ApplySchemaInBackground` 기본 **true** | 기동 후 30초 간격 재시도. 성공하면 그 프로세스는 맞춤을 멈춤. SQL이 늦게 떠도 API 프로세스는 먼저 뜸 |
| `Database:ApplySchemaOnStartup` 기본 **false** | true이면 수신 전에 적용. 실패하면 프로세스 시작 실패 |
| `POST /api/schema/sql` | 지금 적용. 상태는 `GET /api/schema` |

`Apply-DbSchema.ps1`은 SQL Server 전용입니다. `-WhatIf`는 DB에 쓰지 않습니다. MySQL·PostgreSQL은 API 적용만 문서화되어 있습니다.

백그라운드 적용이 끝난 뒤 `DeletedPcRowCleanup`이 한 번 돌고, 그 정리가 실패하면 스키마 맞춤은 끝난 것으로 보지 않고 재시도합니다. 기동 시 적용을 켠 경우에는 이 정리를 백그라운드 성공 조건에서 기다리지 않습니다.

---

## 4. 트랜잭션

스냅샷 저장, heartbeat 저장, 제거 요청의 생성·승인·소비는 `IsolationLevel.Serializable`입니다. 같은 PC의 스냅샷 두 개가 설치 행을 동시에 갈아끼우면 한쪽이 기다리다 실패할 수 있고, 그 경우 클라이언트는 재시도 가능한 실패로 큐에 넣습니다.

사용자 메시지 생성·소비는 `ReadCommitted`입니다. 소비의 멱등은 상태 전이로 맞춥니다. 지정 설치 항목 제거의 생성·취소·소비·결과도 `ReadCommitted`이고, 진행 중 요청은 PC당 하나입니다.

두절 알림 테이블은 PC당 UNIQUE입니다. `ClaimNewlyStaleHeartbeatsAsync`가 행을 넣어야 알림을 보냅니다. API를 재시작해도 같은 두절에 두 통이 나가지 않습니다. heartbeat가 다시 오면 그 행을 지워서, 이후 두절은 새 알림이 됩니다.

---

## 5. 서버가 파일로 가지는 상태

DB 밖에 서버 디스크가 소유하는 것이 있습니다.

| 파일 | 내용 | 잃으면 |
|---|---|---|
| `device-ca.mldsa87.json` | ML-DSA-87 CA 개인키·공개키 JSON. 같은 내용이 `device_ca` 한 행에도 있음 | 파일만 없으면 그 행으로 파일을 다시 씀. 둘 다 없고 DB도 안 되면 새 키를 만들지 않음. 공개키가 다르면 프로세스가 멈춤 |
| `update-packages/` | GitHub에서 받은 ZIP 캐시 | 다시 가져오기 전까지 그 버전 패키지 GET이 404 |
| Worker 핀 행 | 버전, URL, SHA-256, Authenticode 요구, 롤백 분 | DB에 있음. 파일 캐시와 별개 |

CA 파일은 콘텐츠 루트 기준 상대 경로이고 `DeviceEnrollment:CaKeyPath`로 바꿉니다. 기동 때 파일과 `device_ca` 한 행을 맞춥니다. 행이 있고 파일이 없으면 그 행으로 파일을 덮어 씁니다. 파일만 있으면 그 내용으로 행을 넣고, DB가 아직 안 되면 파일로 발급하면서 다시 시도합니다. 둘 다 없고 DB에 닿으면 키를 한 번 만들어 행을 먼저 넣은 뒤 그 행으로 파일을 씁니다. 슬롯은 1이고 그 칸이 유일해서, 프로세스가 둘이면 먼저 넣은 행이 이깁니다. 둘 다 없고 DB도 안 되면 새 키를 만들지 않습니다. 알고리즘·공개키·개인키가 다르면 어느 쪽도 고르지 않고 프로세스를 멈춥니다. 개인키는 관리 화면과 GET API로 나가지 않습니다. 기기 인증서는 PC 행에 있고 이 테이블에 다시 복사하지 않습니다. DPAPI도 ACL도 적용하지 않습니다. [06](./06-device-crypto-and-trust.md).

---

## 6. 멀티 인스턴스

스키마와 업무 행은 DB가 공유합니다. 다음 두 가지는 인스턴스 로컬입니다.

- 사용자 메시지 SSE 허브와 설치 항목 제거 SSE 허브
- 아직 발송되지 않은 알림 채널
- `/api/design` 카운터
- 패키지 서명 워커의 진행

API를 두 프로세스에 두고 로드 밸런싱하면 수집과 조회는 DB 기준으로 맞을 수 있지만, SSE 즉시 전달과 프로세스 메모리에만 있는 알림은 요청이 들어간 인스턴스에 묶입니다. 이 저장소의 설치 스크립트와 systemd 유닛은 서버 한 대를 전제로 합니다.
