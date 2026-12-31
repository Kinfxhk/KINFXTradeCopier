# Known limitations and verification gaps

NinjaTrader 8.1.9.3 is the V2 target. See [the matrix](TEST-MATRIX.md) for tests against this exact source. [Historical evidence](EVIDENCE.json) and the [October baseline](BASELINE-2026-10-14.json) describe other snapshots.

| Area | Current behavior and remaining checks |
| --- | --- |
| #1, #7, #8 · Windows, platform and WPF | Compile with installed assemblies and the NinjaScript Editor. Check per-monitor DPI, keyboard focus, IME, clipboard and four locales in NinjaTrader. A synthetic screenshot cannot verify a connection. |
| #3, #4 · order lifetime and callbacks | Simulated scenarios exercise partial fills, cancellations and late callbacks. Provider thread affinity, acknowledgement timing, disconnection behavior and multi-account latency need real platform observation. |
| #6 · restart | Settings and risk latches persist. A restart cannot reconstruct all provider work. Verify positions and working orders with the provider before another session. |
| #9 · uncertain flatten | The Issues drawer opens request-specific reconciliation. Evidence checks can refuse both verified flat and abandonment. Late callbacks and independent provider confirmation still matter. Never retry blindly. |
| #10, #11 · exits and adoption | Mirror TP/SL mirrors leader exits. It does not create an independent strategy. Start requires clean accounts for the chosen instrument. |
| #12 · divergence | Quantity and price drift are observations. The engine can lock on conflicting evidence. The display does not automatically trade away differences. |

## Operational limits

- Each session uses one exact instrument. Roll estimates and the built-in preset data may be stale. Check the platform and current firm terms.
- A tick after a completed exit only affects future entries. Pausing cannot retract an order already accepted by a provider.
- A high-water mark is local observation. Daily P/L uses the observed baseline. The trading-day boundary never clears a risk latch automatically.
- Saved UI language is shared by the dashboard process. Change it while stopped. Risk edits also require a stopped session.
- If persistence fails, check the settings directory and Logs. Keep the original XML and latch file for review.

See [operating guidance](SAFETY-HOLD.md) and [reproduction steps](SIM-TEST-PLAN.md).
