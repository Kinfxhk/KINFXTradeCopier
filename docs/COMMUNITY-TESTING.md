# Community testing

Pick one reproducible question. Use [portable checks or the Windows runner](BUILD.md) for code and layout. Use [the rehearsal plan](SIM-TEST-PLAN.md) for platform behavior.

Include the commit, production SHA-256, Windows and NinjaTrader versions, test mode, exact steps, expected and actual result, and any exit code. For UI reports include language, display scaling, window size, number of synthetic rows, selected tab and keyboard sequence. For order scenarios include the sequence of state changes with synthetic account labels and relative times.

Keep raw evidence private. Remove account names, emails, machine paths, provider IDs and credentials. Review masked exports before attaching them. Never upload vendor assemblies or workspace XML.

A useful report states which layer was exercised. A dry-run decision, fake callback, simulated platform fill and real provider acknowledgement are distinct observations.
