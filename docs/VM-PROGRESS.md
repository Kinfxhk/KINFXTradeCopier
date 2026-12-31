> **Archive** · This document describes an earlier revision. For V2 use the [build guide](BUILD.md), [operating guide](SAFETY-HOLD.md) and [verification matrix](TEST-MATRIX.md).

# VM progress log / VM 實測進度

Status: **Current integrated candidate NOT accepted for trading.** Historical real-NinjaTrader SIM transactions below belong to their stated older source hashes; the latest baseline is compilation/offline evidence only. Default trading hold remains; funded/live accounts are excluded.
狀態：**目前整合候選版本尚未通過交易驗收。** 下方真 NinjaTrader 模擬交易記錄只適用於各自標示的舊源碼；最新 baseline 為編譯／離線證據。預設交易封鎖保留，不包括 funded／實盤帳戶。

## Real NinjaTrader — 2026-10-15 evening, 5-6 Tradeify sim followers / 晚上補測

Lucid accounts had hit their daily loss, so only Tradeify followers were used. Leader `Sim101`, MNQ 12-26, 1 lot.

| Test | Result |
|---|---|
| Leader Limit copied, price changed 1x then 3x quickly, then cancelled (rival T03) | every follower got each Change and ended at the leader price; cancel mirrored to all |
| Leader quantity 1 -> 2 above Max 1 | followers stayed at 1 (cap), no lock |
| A follower at its loss limit (provider rejects) | 1 Submit, rejected, locked, others filled |
| **Bug fixed:** lone leader stop with an OCO id after an earlier cancelled entry | was copied to nobody and every follower locked after 10 s; the rejected follower logged a line every second. Now copied to all 5, no flood |
| **Bug fixed:** leader stop moved twice (Tradovate) | each follower got 140-350 Changes (Tradovate answers ChangePending with the old price). Now exactly 2 per follower |
| Stop + Limit under one OCO id | 6 Stops + 6 Limits working (leader + 5) |
| Leader closed by Market while its own OCO legs stayed working (rival T04) | followers closed; their mirrored legs stayed working like the leader's, and each follower locked with "Exit order still working on a FLAT account". Cancelling the leader leg cancelled all; Flatten selected + unlock cleaned up. Never auto-cancelled (by design) |
| Closed / disconnected accounts | no longer listed (17 -> 12 rows) |
| P/L colours, account-name column hidden, automatic alias | verified on the real window |
| NT8 export / import | `KINFXTradeCopier-SIMTEST.zip` (release asset) exported by NT, re-imported by NT |
| Leader disconnect attempt (5 followers long 1) | disconnecting the Lucid connection: NT asked "1 open position, disconnect?", Sim101 went ConnectionLost and was Connected again 4 ms later through the Tradeify connection (Simulator accounts belong to every connection). Copier did not lock, the leader exit was then copied to all 5, flat, Stop OK. A real leader disconnect cannot be produced with a Simulator leader on this VM; it stays offline-only |

## Real NinjaTrader — 2026-10-15, source `bfc8a2531acf` + `#define KINFX_SIM_TEST` / 真 NT 實測

Leader `Sim101` (Simulator); followers are prop-firm **simulated evaluation** accounts (Lucid, Tradeify). MNQ 12-26, 1 lot, Ratio 1.

| Test | Result |
|---|---|
| Accounts load automatically (new) | `sim-allow.txt` emptied as for a new user: all 17 NT accounts listed. Start with an unconfirmed follower showed the risk warning naming it; **No** wrote nothing and started nothing; **Yes** appended the line and armed; the next Start showed only the normal window. |
| Dry run window (bug fixed) | after a Dry run session, unticking Dry run still showed `DRY RUN` in the next Start window; fixed, rechecked on real NT. |
| Daily target latch | fired on a Lucid follower (`Target hit`). |
| Flat at limit (new, opt-in per account) | Tgt 5 / DLL 5: 4 s after a copied entry `Daily loss` latched, exactly **one** Flatten request, flat confirmed 4 s later; the leader's later exit was ignored (nothing to close); no retry. |
| Flatten confirmation No / X / Esc (rival bug check, Replikanto 1.7.1.0) | position and orders unchanged for all three; only **Yes** sent the Close. A second Flat on a flat account sent nothing new. |
| 10 followers round trip | Buy 1 / Sell 1: every follower exactly 2 orders, all filled, 0 open afterwards. |

Not shown on real NT: 20–30 accounts, leader disconnect, real partial fills, a stalled provider call, a rejected Flatten, restart recovery.

真 NT（SIM TEST 版）：帳戶自動載入及風險警告（否＝不寫入、不啟動；是＝記住）、每日目標鎖定、單一帳戶「到限平倉」只平倉一次、平倉確認視窗按否／X／Esc 均不會平倉、10 個 Follower 來回交易全部正常。已修正 Dry run 確認視窗顯示錯誤。

## Real NinjaTrader, 11 prop-firm sim followers — 2026-10-14, source `c9fbf2cb3005` + `#define KINFX_SIM_TEST` / 真 NT 11 戶實測

Leader `Sim101` (Simulator), followers 5 Lucid + 6 Tradeify **simulated evaluation** accounts listed in `sim-allow.txt`, MNQ 12-26, 1 lot, Ratio 1. Five further Tradeify accounts at max loss were used only for the rejection test. No funded or live account. Installed by hash (installed = expected SHA-256), compiled with F5 in NT, Dashboard reopened.

| Test | Result |
|---|---|
| Market entry/exit, 11 followers | all 11 submitted within 6 ms of each other; follower fills 0.9–1.2 s after the leader fill |
| Leader TP + SL under one OCO | 11/11 followers got both legs Working (bug fixed: NT raises an `Initialized` update from `CreateOrder` before Submit; it used to refuse every follower TP/SL and lock) |
| Row **Flat** with TP/SL working | TP and SL cancelled, flat confirmed in 3 s, other 10 kept copying, no NT error window |
| Leader SL rejected by NT → OCO TP cancelled | followers mirrored both cancels and locked with “1 lot UNPROTECTED” (by design) |
| **Flatten all** after that | one confirmation naming every account; 11/11 confirmed flat in 4 s; **Stop went DISARMED without an NT restart** (bug fixed) |
| Lucid connection dropped | 5 Lucid locked in under 1 s; 6 Tradeify kept copying a round trip; after reconnect no catch-up, Stop worked (bug fixed: rebuilt filled history after a reconnect blocked Stop) |
| Daily loss 5 on one follower | latched `Daily loss`; Start refused for it only; unlock refused while the loss persisted, accepted after DLL set to 0 |
| Max-loss follower | provider Rejected the copy; account locked; exactly 1 Submit, no retry, no market fallback; other follower filled |
| “Ask before” switches (new) | unticking *Flat (row)* wrote `confirm-prefs.txt`; the next row Flat ran with no window and the log said `Confirmation skipped`; re-ticking removed the line. Flatten all was still asked. |

Not shown on real NT: the daily **target** latch firing (P/L never reached the target), real partial fills, 20–30 accounts, a stalled provider call, restart recovery, multi-monitor DPI. NT's own error window for the rejected leader stop belongs to the leader order, not to the copier.

真 NT（SIM TEST 版）：1 個 Simulator Leader、11 個 Prop Firm 模擬評估帳戶。已修正三個只在真 NT 出現的問題（TP/SL 被拒、斷線重連後無法停止、全部平倉後無法停止），並加入可自訂略過的確認視窗。未測：每日目標觸發、真實部分成交、20–30 戶、重啟還原。

## Exact-candidate baseline — 2026-10-14 (no new orders)

Candidate commit `9bb76a5282816044bede18a51d5f608251bf5e17`; source SHA-256 `d70b8a49ceeb87e2207fe5c9811203723ea7f0edae90d18ebeab334a10e210a5`; transformed SIM source SHA-256 `cdbf9339a6647ea20aa525ea7a0406e6ddeefb1e0bea1774148cd7369c243740`.

- **Compiled outside the NT process:** default and SIM TEST against installed NT 8.1.8.3 assemblies, both exit 0. Default diagnostics: CS0649 × 9 (unassigned fields) and CS1701 × 1168 (reference identity); SIM: CS1701 × 1293. These warnings are not a count of product defects. This baseline does not establish a new F5 compile/load inside NinjaTrader.
- **Offline on the Windows VM:** pure 38/0; puresim 38/0; engine 212/0; enginesim 233/0; independent 24 PASS / 1 FAIL, zero harness errors. Known FAIL `ExplicitManualFlatReconciliationAvailable` remains visible: the explicit recovery seam is absent (#9); a decided no-retry policy is not a recovery implementation.
- **WPF offline host:** 50 PASS / 0 FAIL, exit 0. This instantiated the real Dashboard with synthetic fixture state, not a broker acceptance run.
- **Scratch installer:** six cases (preview, install, reinstall/backup, duplicate refusal, remove, missing-folder refusal) met expected exits and exact transformed source bytes. Only a fake Documents tree was used; not a clean real-NinjaTrader install/release test.
- **Real NT read-only/control observation:** Dashboard/tab state read through UIA; an existing disconnect latch was explicitly unlocked through the exact-account confirmation and the log confirmed it remained disarmed. No new orders were sent in this baseline. This is not #9 reconciliation proof.
- **Incident retained:** the first VM launcher failed because Windows PowerShell Stop preference treated normal native git stderr as terminating. Corrected git exit-code handling ran the full seven-mode baseline; the initial incident was retained separately, not counted as a product RED.

Machine-readable counts, result hashes and WPF case names: [BASELINE-2026-10-14.json](BASELINE-2026-10-14.json). Open safety/acceptance gates: #3 basic shared-OCO provider behavior, #4 real threading/lifecycle, #7 exact-candidate acceptance, #9 explicit reconciliation. Flatten selected/all, risk thresholds, rejection lock, provider timing/isolation and clean installation still need exact-candidate real-system acceptance. No progress level was raised from this baseline.

## Historical 2026-10-12 initial installation snapshot

At this early snapshot the SIM TEST build had compiled and loaded, and no order had yet been sent. That statement is historical; later transaction evidence is recorded below.

## Verified in NinjaTrader (no orders) / 已驗證（未下單）
- SIM TEST source compiles in NinjaScript Editor: no compile errors in the NT log.
- Dashboard opens; all four tabs (Dashboard / Copy / Risk / Logs) open without freezing NinjaTrader; Refresh and the bulk buttons raise no errors (pressed with nothing selected, so no settings changed).
- Header, Start tooltip and Logs note follow the build (SIM text in the SIM build, REVIEW HOLD text in the default build).
- Start / Flatten selected / Flatten all / Batch are enabled in the SIM build only.
- Default Leader is `Sim101` when no earlier choice is saved.

## Finding: prop-firm sim accounts are invisible by default / 發現
Evaluation accounts on Tradovate-based connections (e.g. Lucid, Tradeify) sit under a connection NinjaTrader records as `Mode=Live`, and `Account` has no Live/Demo field. Provider-only filtering therefore hides them.
Fix (SIM TEST build only): an operator allow-list `Documents\NinjaTrader 8\templates\KINFXTradeCopier\sim-allow.txt`, one line per account: `EXACT ACCOUNT NAME = optional alias`. Exact, case-sensitive match; empty, missing or unreadable file = Simulator / Playback only. The alias is display text only and never decides eligibility. The default build is unchanged and still blocks every account.
**Risk:** the operator attests the account is simulation. A wrong entry would let the copier send orders to a funded account.

## Added 2026-10-12 / 新增
- **Dry run** (SIM TEST build only; Risk tab checkbox, off by default): the engine decides and logs every Submit / Change / Cancel / Flatten as `DRY RUN would send to <account>: ...` and sends nothing. Fixed for the whole session (refused while attached); the Start and Flatten confirmations say so. The default build has no such member.
- **Competitor-issue replay**: `RejectedProtectiveStopLocksAndNeverResubmits` (a follower protective STOP is rejected by the exchange after the leader's stop filled, cf. a public issue on another NT8 copier). Required: lock, no resubmission, no market-order fallback, no automatic flatten. Mutants: market-fallback turns it red; removing both lock paths turns it red; removing only one lock path does not (the second path still locks), which is why the case also checks the three non-actions.
- **Verified on the VM (real .NET Framework + NT 8.1.8.3 assemblies), source ahead of `3739528`:** pure 31, puresim 31, engine 152, enginesim 173, independent 24 with 1 known FAIL (`ExplicitManualFlatReconciliationAvailable`, issue #6, unchanged). Python hold guard OK. These replace the earlier statement that C# tests were not run locally: they now run on the VM.
- Fixed a mistake in my own SIM-only tests: they did not compile, so `enginesim` had silently run 36 cases. Lesson: compare the PASS count before and after, not only the absence of FAIL.

## Added later the same day / 同日再加
- **Start confirmation now shows the plan**: leader, instrument, and per follower its Ratio and the lots it will copy for a sample leader order of 2 (`ratio 0.3 → 0 lots (would NOT copy)`). It calls `RiskPolicy.Quantity`, the same function the engine uses, so the preview cannot disagree with behaviour. New pure case `StartSummaryListsLeaderRatioAndExpectedQuantity`. The sample size is fixed at 2 and is a preview, not a limit.
- **CodeQL** workflow for C# (`build-mode: none`, `security-extended`). It reads the source only: a hosted runner has no NinjaTrader assemblies, so it cannot compile the AddOn or run the engine suites. First run: 9 of 9 C# files scanned, 0 alerts. That is a static scan result, not evidence of engine safety.
- Offline status after these changes: Python 457 OK (2 skipped), `verify` OK, `compile` and `compilesim` OK, pure 32, puresim 32, engine 152, enginesim 173, independent 24 with the same 1 known FAIL. NinjaTrader 8.1.8.3 compiled the SIM build with no errors.

## Not done yet / 未做
- First Leader -> Follower copy with real orders (needs a live data feed; market was closed).
- Flatten and Stop-when-flat on real sim accounts.
- ATM mirroring, disconnect/reconnect, late fills, restart recovery.
- "N ticked / M accounts" next to the Start button (the footer already shows it); instrument drop-down.
- Windows CI that runs the engine suites needs NinjaTrader assemblies; not possible on a hosted runner without redistributing them.

## Test limits / 限制
- The author host has no C# compiler; the C# suites run in the VM (see above). Python guard tests: 11 OK (1 skipped).
- Trading in the default build remains disabled. This log does not lift the hold.

## Real NinjaTrader 8.1.8.3 (KinTest VM), 2026-10-13, source `28bc4bb3bc47` + `#define KINFX_SIM_TEST` / 真 NT 實測
Leader `Sim101` (simulated feed) -> Follower A (Lucid) and Follower B (Tradeify), using nonidentifying aliases; all private account-name fragments are withheld (operator-attested in `sim-allow.txt`). Ratio 1, Max 1, no Dry run (the Start dialog was read first: 2 followers, MNQZ6, no `DRY RUN`). Offline suites on the VM at the same source hash: enginesim 207/207, puresim 32/32, independent 24 PASS + 1 known FAIL (`ExplicitManualFlatReconciliationAvailable`), compilesim OK. The SIM TEST build compiled in NinjaTrader (DLL timestamp moved) and the Dashboard reloaded with a new **Flat** column.

Observed (trace `Cbi.Account.*` lines are the evidence, not the UI):
- **Buy 1 market on Sim101:** both followers submitted Buy 1 within ~0.1 s of the leader fill and filled ~0.45 s later; both followers Long 1.
- **Per-account Flat on Lucid only** (button -> confirmation text `FLAT ONE ACCOUNT. FLATTEN exactly 1 account(s), only MNQZ6 | <the Lucid account name>`, answered Yes only after the text matched): exactly one `Close` Sell 1 Market was created for Lucid, filled in ~0.25 s; Lucid went Flat; **Tradeify was untouched and stayed `Copying`**; no latch was written; Lucid read `Off`.
- **Leader Sell 1 afterwards:** only Tradeify received the copied exit (Sell 1 market, filled, Flat). Lucid got nothing, as designed. After the exit Tradeify also reads `Off` (the existing "re-tick after an exit" behaviour).
- **Flat with a working order:** a leader passive Buy Limit 30700 was copied to both followers (Working). Flat on Lucid cancelled **only Lucid's** `KTC>` Limit (Cancel0 -> CancelPending -> Cancelled); Tradeify's stayed Working until the leader order was cancelled, which was then mirrored to Tradeify. No locks at any point.
- **Declined confirmation:** answering No to the Flat dialog sent nothing (no `Close` order created for that account).
- The stale `Exit could not obtain closable exposure within 10s` latches left by the earlier build were unlocked through the normal prompt (account name and unlock wording matched) before Start.

**The original lock sequence was then replayed on real NT** (same build): Buy 1 / Sell 1 twice, a passive Buy Limit 30700 (copied, then cancelled by the leader and mirrored), Buy 2 market (followers sent nothing: above the 1-lot cap), Sell 1. Both followers stayed `Copying` and flat with no latch after more than 10 s; the trace shows no follower order for the Buy 2 and none for the Sell 1. On the previous build this ended in `Exit could not obtain closable exposure within 10s` on both followers.

**Re-run after the market-exit fix (2026-10-13 20:04, source `20dc6707c9e6`, same two followers):** Buy 1, then Stop and Limit under one OCO id (both copied to both followers, Working), per-account Flat on Lucid (its stop and target cancelled, closed, other follower untouched), then a leader Sell 1 Market: Tradeify copied it (Filled, flat) and its stop and target were cancelled once each; Lucid logged `leader exit ignored, nothing to close`; neither locked. Before the fix this exact sequence locked Tradeify after 10 s. A stop and a target WITHOUT a shared OCO id still lock (open, see KNOWN-ISSUES).

**Real disconnect / reconnect (2026-10-13 20:17-20:33, source `20dc6707c9e6`):** both followers held 1 lot with a copied stop; NinjaTrader's Connections menu disconnect button was pressed for **Lucid only** and the Warning (`You have 4 active order(s). You have 2 open position(s). Do you really want to disconnect?`) answered Yes. Observed: Lucid `status=Disconnected` at 20:28:03; the copier locked **only Lucid** within 1 s (`LOCK: Disconnected`); Tradeify kept `Copying`. A new leader limit placed while Lucid was down was copied to Tradeify within 0.2 s and **never** to Lucid. After Lucid reconnected (connection table `Connected`) it stayed `Locked` and received **no catch-up order**. Flatten all then closed all three accounts and cancelled every working order. Not covered: the leader's own connection dropping, a disconnect in the middle of an order, and a reconnect with the follower's order filled meanwhile.

Limits of the earlier `28bc4bb3bc47` run: Flat with protective TP/SL and real reconnect were not yet exercised there; the later `20dc6707c9e6` runs above supplied those limited historical observations. Still not covered on the current candidate: a provider-rejected Flat, a disconnect during Flat, and the 20 s confirmation window on a slow connection. None of the historical observations proves resolution of a hidden accepted Flatten request.
