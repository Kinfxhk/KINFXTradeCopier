# KINFX Trade Copier

[繁體中文](README.zh-HK.md) · [English](README.en.md) · [日本語](README.ja.md) · **한국어**

[![License: MIT](https://img.shields.io/badge/License-MIT-E7BC67.svg)](LICENSE)
[![NinjaTrader](https://img.shields.io/badge/NinjaTrader-8.1.9.3-42D6A0.svg)](docs/BUILD.md)
[![Portable Checks](https://github.com/Kinfxhk/KINFXTradeCopier/actions/workflows/portable.yml/badge.svg)](https://github.com/Kinfxhk/KINFXTradeCopier/actions/workflows/portable.yml)
[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-Support-FFDD00?logo=buy-me-a-coffee&logoColor=black)](https://buymeacoffee.com/kinfxhk)

무료 오픈소스(MIT) **NinjaTrader 8 다중 계좌 트레이드 카피어(V2)**입니다. 리더 계좌의 지정 종목 주문을 여러 팔로워 계좌로 동기화하며, 계좌별 수량 규칙·최대 보유 한도·로컬 위험 관리 기준을 독립적으로 설정할 수 있습니다.

V2는 **단일 표준 빌드**로 제공되어 **Sim, Playback, Prop Firm Eval, Funded, Live**를 포함한 모든 연결된 NinjaTrader 8 계좌를 제한 없이 지원하며, 언제든 전환 가능한 **모의 실행(Dry Run)** 모드를 기본 내장합니다.

![KINFX Trade Copier V2 모니터 화면(합성 데모)](docs/screenshots/tour-monitor-ko.png)

> **실행 모드 안내:** **Dry Run(모의 실행)**이 켜져 있으면 판단만 기록하고 주문을 전송하지 않습니다. 끄면 **복사 시작** 시 실제 주문이 전송되며, 복사가 중지된 상태에서도 청산 버튼은 즉시 동작합니다. 확인 전 계좌명과 만기월을 반드시 확인하세요.

---

## 주요 기능

- **계좌 유형 제한 없음**: Sim / Playback / Eval / Funded / Live 모든 연결 계좌가 동일한 흐름으로 동작하며 단일 `.cs` 파일로 설치됩니다.
- **유연한 수량 및 한도 제어**: **비율(Ratio)** 및 **고정 수량(Fixed)**, 반올림(**Floor / Nearest / Ceiling**), 기본 상한 **10계약** 및 **한도까지 축소(Clamp) / 건너뛰기(Skip)**를 지원하며 편집 시 리더 1 / 2 / 5계약 기준 복사 수량을 실시간 미리보기합니다.
- **익절·손절 동기화 및 자동 재팔로우**: **익절·손절 주문 동기화(Mirror TP/SL, OCO 그룹 할당)**와 **자동 재팔로우(기본 켜짐)**를 지원하며, Fixed 모드의 분할 청산 및 추가 진입 보호 수량도 보유 비율에 맞춰 정확히 조정합니다.
- **로컬 위험 관리 및 프리셋**: 계좌별 일일 수익 목표(Tgt), 일일 손실 한도(DLL), 한도 도달 시 청산, 순자산 하한, 로컬 추적 낙폭, 일관성 참고치와 편집 가능한 Prop Firm 프리셋 및 체크박스 기반 **일괄 적용(Bulk Apply)**을 제공합니다.
- **명확한 청산 범위와 대조 패널**: 단일/선택/관리 중 팔로워 청산 범위 분리(리더는 별도 체크 시에만 포함), 중복 청산 방지, 잠금 및 미확정 청산을 다루는 **문제 및 대조** 패널을 제공하며 기존 XML v2는 `.v2.bak` 백업 후 XML v3로 자동 마이그레이션됩니다.
- **4개 언어 Obsidian 다크 UI**: **모니터 / 설정 / 로그** 3개 탭 + 상시 문제 패널로 정리되었으며 **한국어, English, 繁體中文, 日本語**, 알림음, 접이식 이메일 알림(NT8 Share Services), 마스킹 로그 내보내기를 지원합니다.

---

## 다섯 단계로 시작하기

1. NinjaTrader 8을 한 번 실행한 뒤 저장소 루트에서 PowerShell로 [설치 프로그램](scripts/install.ps1)을 실행하고(표준 소스 복사·자동 백업·SHA-256 검증) **NinjaScript Editor**에서 **F5**를 누릅니다:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
   ```
2. **New → KINFX Trade Copier**를 열고 사용할 계좌를 연결한 뒤 **새로 고침**을 누릅니다.
3. **리더**와 정확한 **종목**을 선택합니다(**선택 ▾**에서 주요 선물을 고르고 NinjaTrader에서 최근월물을 확인하세요).
4. 팔로워를 체크하고 **편집**에서 리더 1 / 2 / 5계약 기준 복사 수량과 한도·위험 설정을 확인합니다. 시작 전 선택한 모든 계좌는 해당 종목 포지션 및 미체결 주문이 없어야 합니다.
5. **Dry Run** 또는 일반 실행을 선택한 뒤 **복사 시작**을 눌러 범위를 확인합니다. 창을 다시 열어도 자동으로 복사가 시작되지 않습니다.

> 미리보기 및 안전한 제거(설정 유지): `.\scripts\install.ps1 -WhatIf` · `.\scripts\install.ps1 -Remove`

---

## 화면 둘러보기

### 모니터

- **상단 상태 및 세션 바**: 단일 엔진 스냅샷으로 상태 배지(중지됨 / 복사 중 / 일시 정지 / 오류), Dry Run 표시, 상시 **문제** 버튼 및 언어 전환을 제공합니다.
- **4개 요약 카드**: 활성 / 선택 계좌, 일시 정지 / 잠금, 보호되지 않은 계약 수, 팔로워 손익(하단과 동일, 서로 다른 통화는 합산하지 않음).
- **제어 및 청산**: 체크로 팔로우 대상을 정하고 Ctrl/Shift 선택으로 일괄 편집이나 청산이 가능합니다. **신규 진입 일시 정지** 중에도 기존 청산 주문은 계속 관리되며, **팔로워 계좌 청산**은 현재 관리 중인 팔로워만 대상으로 합니다(리더 포함은 별도 체크 필요). `Ctrl+F` 검색, `Esc` 초기화, **열 선택 ▾**으로 괴리·잔고·Tgt/DLL 등 14개 추가 열을 켜고 끌 수 있습니다.

### 설정

![KINFX Trade Copier V2 설정 화면(합성 데모)](docs/screenshots/tour-settings-ko.png)

| 카테고리 | 설정 내용 |
| --- | --- |
| **계좌 설정** | 계좌 검색 및 다중 선택, 4탭 계좌 편집(1/2/5계약 미리보기 포함)과 항목 선택형 일괄 적용(별칭·기준값·잠금 이력 유지), 기록된 손익 기준값·최고 순자산·잠금 상태 확인. |
| **복사 기본값** | 새 계좌의 Ratio/Fixed, 반올림, 최대 계약(기본 10), Clamp/Skip, 익절·손절 동기화(켜짐), 자동 재팔로우(켜짐)를 설정하고 선택한 팔로워에 명시적으로 적용. |
| **위험 및 프리셋** | 자료 기준일과 변경 미리보기를 확인하며 프리셋 적용. 개인 일일 목표는 유지하고 선택적 DLL 적용 여부를 직접 선택. |
| **세션 및 거래일** | Dry Run 및 확인 창 옵션, Windows 표준 시간대, 거래일 변경 시각과 동작(일시 정지/알림), 포지션 정리 후 수동 기준값 재설정. |
| **알림 및 표시** | 알림음, 접이식 이메일 알림(NT8 Share Services) 및 대기 시간, 괴리 경고 틱 수, 통화 기호 표시 및 설정 폴더 경로 확인. |

> 익절·손절 동기화를 꺼도 시장가 청산은 계속 복사됩니다. 로컬 추적 낙폭은 기록된 최고 순자산을 기준으로 계산되며 일관성은 입력한 이력에 따른 참고치입니다.

<details>
<summary>추가 화면 보기: 문제 및 대조 패널 / 로그 탭</summary>

#### 문제 및 대조
잠금 사유와 대기 중인 청산 요청을 한눈에 보고, 공급자의 실제 포지션과 미체결 주문을 확인한 뒤 대조 확정·포기·잠금 해제를 수행할 수 있습니다([운영 가이드](docs/SAFETY-HOLD.md)).

![KINFX Trade Copier V2 문제 및 대조(합성 데모)](docs/screenshots/tour-issues-ko.png)

#### 로그
레벨·계좌·텍스트 필터, 일반 텍스트 전환, 선택 복사, 계좌명과 이메일이 마스킹된 내보내기를 지원합니다.

![KINFX Trade Copier V2 로그 화면(합성 데모)](docs/screenshots/tour-logs-ko.png)

</details>

> 위 화면은 실제 WPF 컨트롤과 합성 데모 데이터로 생성되었습니다([Tour.cs](docs/screenshots/Tour.cs)). 실제 계좌나 체결 기록이 아닙니다.

---

## 호환성, 검증 및 문서

- **대상 환경**: Windows · **NinjaTrader 8.1.9.3** · .NET Framework 4.8 · C# 7.3
- **설정 폴더**: `Documents\NinjaTrader 8\templates\KINFXTradeCopier\`(업그레이드 및 제거 시 유지)
- **검증 현황**: Windows NT8 8.1.9.3 컴파일, C#/WPF 테스트 429건, Python/PowerShell 테스트 471건 및 단일 Sim 환경 실기 컴파일·UI 점검을 통과했습니다. 다중 실계좌 체결 및 회사 규정 준수 검증은 사용자의 책임입니다.
- **관련 문서**: [빌드 및 검증](docs/BUILD.md) · [운영 가이드](docs/SAFETY-HOLD.md) · [알려진 제한](docs/KNOWN-ISSUES.md) · [검증 목록](docs/PROGRESS.json) · [보안](SECURITY.md) · [기여 방법](CONTRIBUTING.md)

---

## 면책 및 후원

[MIT 라이선스](LICENSE)로 보증 없이 현 상태 그대로 제공됩니다. 사용 및 거래에 따른 모든 위험은 사용자가 부담하며, 연결·체결·공급자 동작으로 인한 지연이나 차이 및 각 회사 규정 준수는 보장하지 않습니다.

메인테이너 링크 및 Prop Firm 자료(일부 제휴/추천 링크 포함, 본 오픈소스와 무관): **<https://linktr.ee/kinfx>**

**[☕ Buy Me a Coffee](https://buymeacoffee.com/kinfxhk)** · **[GitHub Sponsors](https://github.com/sponsors/Kinfxhk)**
