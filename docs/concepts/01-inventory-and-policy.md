# 01. 수집, 정책 매칭, 라이선스 할당

[00](../00-overview-and-architecture.md)의 수집이 실제로 어떤 레코드를 만들고, 한 소프트웨어에 정책이 여러 개 맞을 때 무엇을 고르는지를 설명합니다.

구현은 `RegistrySoftwareInventoryCollector`, `SoftwarePolicyMatcher`, `RelationalDataContext.SaveSnapshotAsync`에 있습니다. 저장 구현 파일 이름은 `SqlServerDataContext.*.cs`로 남아 있고, repository 클래스도 `SqlServer*`이지만 접속 dialect는 `Storage:Provider`를 따릅니다.

---

## 1. 수집이 보는 범위

Uninstall 키의 표시 이름, 버전, 게시자, 설치 위치 같은 레지스트리 값이 설치 소프트웨어 한 행입니다. 실행 중인 프로세스 목록도, 파일 시스템 전수 검색도 아닙니다. 레지스트리에 자신을 남기지 않는 휴대용 실행 파일은 보이지 않습니다.

접근 거부된 키는 그 키만 건너뜁니다. 한 사용자의 하이브가 잠겨 있다고 수집 전체가 실패하지는 않습니다. 로드되지 않은 사용자 하이브(`HKEY_USERS`에 없는 SID)는 이번 주기에 없습니다. 그래서 한 PC의 스냅샷은 "지금 이 머신에서 읽을 수 있었던 Uninstall 항목"입니다.

OS 문자열은 소프트웨어 행이 아닙니다. PC 행의 설명 필드로 올라갑니다.

---

## 2. 스냅샷은 차이 목록이 아니다

`POST /api/inventory/snapshots` 본문은 그 PC의 **현재 설치 전체**입니다. 서버는 해당 PC의 설치 소프트웨어 행을 이번 목록으로 바꿉니다. 증분 INSERT/UPDATE/DELETE를 클라이언트가 계산해 보내지 않습니다.

이 선택을 한 이유는 삭제입니다. 이전에 있던 소프트웨어가 이번 목록에 없으면 행이 사라져야 합니다. 클라이언트가 "지워진 이름"을 따로 보내지 않아도, 전체 교체가 삭제를 표현합니다.

반대 효과도 있습니다.

- 큐에 오래된 전체 스냅샷이 남아 있으면, 그것을 먼저 적용한 뒤의 최신 스냅샷이 다시 덮어씁니다. 그래서 Worker는 큐가 비기 전에 새 스냅샷을 전송하지 않습니다. 순서는 [03](./03-agent-scheduler-and-queue.md)입니다.
- PC별 라이선스 할당(`company_pc_sw_license`)은 설치 행과 다른 테이블이라 스냅샷 교체 뒤에도 남습니다.
- 정책 자체도 스냅샷으로 지워지지 않습니다.

본문 상한은 8 MiB입니다. 넘으면 413이고, 스냅샷은 저장되지 않습니다.

기기 증명이 없으면 400이고 저장하지 않습니다. 등록된 기기 코드는 저장된 공개키와 맞는 증명만 통과합니다. [06](./06-device-crypto-and-trust.md).

---

## 3. 정책이 분류를 정하는 방법

분류 값은 `white`, `managed`, `black`, `unclassified`입니다. 정책 테이블에 넣을 수 있는 값은 앞의 셋입니다. `unclassified`는 맞는 정책이 없을 때의 결과입니다.

`SoftwarePolicyMatcher.Match`는 사용 중인(`Enabled`) 정책만 봅니다.

| 순서 | 규칙 |
|---|---|
| 이름 | `productName`이 설치 이름과 맞아야 함. 정확 일치, `*` / `?`, 또는 접두사 `re:` 정규식 |
| 게시자 | 정책에 publisher가 있을 때만 추가 조건. 같은 패턴 문법 |
| 버전 | 없으면 통과. 정확·와일드카드(`16.*`) 또는 비교(`>=17.0`). 쉼표는 AND (`>=17.0,<18.0`) |
| 강도 | 여러 정책이 맞으면 rank는 **black(0) > managed(1) > white(2)**. 숫자가 작은 쪽이 이김 |
| 특이도 | 같은 강도면 점수가 큰 쪽. 정확 이름 4, 와일드카드 2, `re:` 1, 게시자 +2, 버전 패턴 +1, 이름 길이(최대 64) |

정규식은 `RegexMatchTimeout` 100ms이고, 컴파일 결과는 프로세스 메모리에 캐시합니다. 타임아웃 나거나 패턴이 잘못되면 그 정책은 이번 이름에 맞지 않는 쪽으로 처리됩니다. 저장 API의 패턴 검증은 `SoftwarePolicyValidator`가 따로 합니다.

매칭 결과는 설치 소프트웨어 행의 `classification`에 저장됩니다. 정책 생성·수정·삭제도 그 정책이 걸리거나 빠지는 설치 행을 같은 트랜잭션에서 다시 맞춥니다. 이름에 `*` `?` `re:`가 없는 정책, 버전만 다른 정책, 삭제도 포함합니다. 다시 맞는 행이 블랙이면 위반 행을 바로 만들고, 블랙이 아니면 그 PC의 해당 소프트웨어 위반을 지웁니다. 같은 PC에 같은 이름의 버전이 여러 개면 하나라도 블랙인 동안 위반 행은 남습니다. 이 저장은 webhook/SMTP 알림을 보내지 않습니다. 알림은 스냅샷에서 새로 생긴 위반만 받습니다.

소프트웨어 목록에서 제품 이름 전체의 분류를 바꿀 때는 `PUT /api/inventory/software/classifications`를 씁니다. 한 요청에 최대 100개이고 한 트랜잭션이며, 그 이름의 설치 행과 위반도 같이 맞춥니다.

---

## 4. 회사 라이선스와 BYO

`managed` 정책만 `defaultLicenseSource`로 `company` 또는 `byo`를 가질 수 있습니다. 설치 행마다 PC별 덮어쓰기가 있으면 그 값이 유효 소스가 되고, `null`로 지우면 정책 기본으로 돌아갑니다.

API는 `PUT /api/inventory/devices/{deviceCode}/software/license-source`입니다. 소프트웨어 집계의 `managed`는 `companyCount`, `byoCount`, `unassignedCount`를 나눕니다.

이 값은 벤더에 남은 시트 수와 자동으로 맞춰지지 않습니다. 운영자가 대장에 남기는 할당입니다.

---

## 5. 블랙리스트 위반 행

분류가 `black`인 설치 항목은 위반 테이블에 PC + 소프트웨어 이름당 한 행입니다. 최초 적발 시각은 유지하고 마지막 발견 시각만 갱신합니다. 이번 스냅샷에 더 이상 없거나 블랙이 아니면 그 PC의 해당 위반 행은 삭제됩니다.

알림은 **이번 저장에서 새로 생긴 위반**만 큐에 넣습니다. 이미 있던 위반을 매 스냅샷마다 다시 보내지 않습니다. 발송 실패는 저장을 롤백하지 않습니다. [08](./08-async-notifications-and-failure.md).

정책 삭제 시 관련 위반은 FK `ON DELETE CASCADE`입니다.

---

## 6. 조회에서 보이는 것

| 질문 | API |
|---|---|
| PC 목록, 마지막 heartbeat | `GET /api/inventory/devices` |
| 한 PC의 설치 전체 | `GET /api/inventory/devices/{deviceCode}` |
| 소프트웨어별 설치 대수 | `GET /api/inventory/software` |
| 그 소프트웨어가 깔린 PC | `GET /api/inventory/software/devices?name=` |
| 현재 블랙 위반 | `GET /api/violations` |

페이징 기본은 JSON `take=100`, CSV `take=10000`, 최대 10000입니다. `search`의 `%`, `_`, `[`는 이스케이프된 부분 일치입니다. CSV는 UTF-8 BOM입니다.

`staleAfterHours`는 마지막 heartbeat가 없거나 그 시간보다 오래된 PC만 남기는 **조회 필터**입니다. 운영 알림의 두절 기준은 따로 `Notifications:StaleHeartbeatThreshold`(기본 24시간)입니다. 둘을 같은 숫자로 맞춰 두지 않으면 화면과 메일이 다르게 보일 수 있습니다.

---

## 7. 범위 밖

| 항목 | 현재 |
|---|---|
| WMI, `Win32_Product`, 프로세스 목록 | 수집하지 않음 |
| 설치 경로의 파일 해시로 위변조 탐지 | 없음. 레지스트리 표시 값 |
| 벤더 라이선스 서버 동기화 | 없음 |
| 스냅샷 이력 테이블 | 없음. 최신 설치 목록만 유지 |
| 정책 저장이 블랙리스트 알림을 보냄 | 없음. 위반 행은 바로 맞추고, 알림은 다음 스냅샷의 새 위반만 |
