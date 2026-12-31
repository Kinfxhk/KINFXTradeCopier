# Controlled NinjaTrader rehearsal

Use an isolated simulator workspace and deliberately chosen simulation accounts for this procedure. The standard build can transact on all connected accounts. Start by checking the exact source hash, editor compile, connection identity and instrument expiry.

| Step | Exercise | Observe and record |
| --- | --- | --- |
| Prepare | Select a flat simulation leader and one flat simulation follower with no working orders. Leave an unrelated account unticked. | Header stopped, correct names, instrument, sizing and confirmations. |
| Preview | Select Dry Run and Start. Observe a simulated leader order and exercise pause, resume and stop. | Logged decisions only. No copier order on the follower. Mode stays fixed while attached. |
| Controlled copy | After verifying clean simulation accounts again, stop, turn off Dry Run and confirm the displayed scope. Use a small synthetic order in the simulator. | Compare order quantities, price changes, cancel acknowledgements, fills and exits with the platform. Check the unrelated account. |
| Pause | Pause new entries, observe existing exits, then resume. | No catch-up for entries observed while paused. Record any working order fills. |
| Scope | Open row and selection flatten confirmations and cancel them. Inspect managed followers and the initially unchecked leader option. | Cancel leaves orders unchanged. Any separately authorized simulation flatten must target exactly the confirmed scope. |
| Recovery | Rehearse uncertain acceptance with the independent fake fixtures. For an actual discrepancy stop the exercise and inspect Issues. | Record the request, provider evidence, outstanding calls and response. Do not deliberately interrupt a live provider. |
| Close | Verify settled flat positions and no orders, then Stop and reopen. | Settings and latches persist. A fresh Start is required. |

Abort if account identity, exposure, working orders or callbacks differ from expectations. Pause new entries, inspect the provider directly and follow [reconciliation guidance](SAFETY-HOLD.md). Keep the [report](COMMUNITY-TESTING.md) free of personal data.
