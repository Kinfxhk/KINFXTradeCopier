# V2 operating safety

## Archival note

Older revisions used separate restricted and simulator builds. Their instructions apply only to the [archived snapshots](EVIDENCE.json). V2 uses one source file and supports all connected accounts, including Sim, Eval, Funded and Live. A saved account name does not establish the account type. Verify the actual connection in NinjaTrader.

## Before starting

- Match the leader, exact instrument, expiry and ticked followers. Check provider positions and working orders for every selected account.
- Check the size preview and caps. Pick **Dry Run** for a decision-only session. When it is off, the copier can submit orders and flatten positions. The mode is fixed while attached.
- Leave confirmations enabled while learning the workflow. A detached row can be flattened without starting a session. Read the exact scope every time.

## When something changes

Pause Entries prevents later entries. Working orders may still fill. Exits remain managed. Resume applies only to future entries. Stop can be refused while exposure or unsettled evidence remains.

For a lock, unexpected position or unresolved flatten, open **Issues**. Compare the exact account, contract and request ID with the provider's position, working orders, executions, pending callbacks and calls. If acceptance is unclear, avoid issuing another request. Contact the provider when the evidence cannot be reconciled.

- **Confirm Verified Flat** requests the engine's settled-flat check. A zero position display alone is insufficient.
- **Abandon Flatten** asks the engine to end tracking of that request when the remaining exposure evidence permits. It cannot reverse provider work or guarantee an order was cancelled.
- **Unlock** requires a separate confirmation after the session stops, the instrument is clean, the connection is available and the risk limit has cleared. Unlock does not start copying.

Preserve the daily logs and review later activity. A late fill can change exposure again. Follow [the controlled test plan](SIM-TEST-PLAN.md) for a rehearsal.
