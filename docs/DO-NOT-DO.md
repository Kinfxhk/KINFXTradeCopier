# Operations that need extra care

| Avoid | Reason and response |
| --- | --- |
| Editing a managed follower order in parallel | Manual activity can conflict with copier-owned orders. Pause entries and check both position and order history before intervening. |
| Assuming Pause cancels entries | Existing working orders can still fill. Verify them with the provider. |
| Treating Stop as a flatten command | Stop waits for settled, flat evidence. Use the specific flatten action only after checking the account list and instrument. |
| Repeating a failed or timed-out flatten | Acceptance can be unknown even after an exception. Check the provider and open Issues → Reconcile. |
| Clearing XML, deleting latches or resetting baselines to silence warnings | These actions can obscure unresolved exposure or change local P/L. Reconcile first, then request an explicit unlock. |
| Relying on a template as a current firm rule | Review each cap, drawdown and daily loss value, including the instrument multiplier. |
| Posting logs or settings publicly | Daily files, addresses and aliases can identify a user. Export a masked subset and review it manually. |

Read [the recovery procedure](SAFETY-HOLD.md) before acting on uncertain order state.
