# Roadmap

V2 brings the session snapshot, explicit execution mode, scoped flatten and reconciliation, sizing defaults and the three-page dashboard together. [PROGRESS.json](PROGRESS.json) identifies the source and test fixtures.

## Next verification work

1. Run [all Windows modes](BUILD.md) against the installed 8.1.9.3 assemblies. Record compiler diagnostics and regenerate the synthetic four-language tour.
2. Exercise the desktop matrix at 100–200% scaling and test the window inside the NinjaTrader workspace.
3. Use [controlled simulation](SIM-TEST-PLAN.md) to check identity changes, delayed confirmations, disconnects, recovery and account count scaling.
4. Review callback retention and restart evidence before expanding order behavior.

Separate future proposals include independent exits, position adoption and instrument mapping. Each needs a defined exposure model, reproducible tests and provider evidence. [Known issues](KNOWN-ISSUES.md) tracks the boundaries.
