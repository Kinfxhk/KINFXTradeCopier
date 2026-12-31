# Contributing

Start with the [developer guide](docs/DEVELOPERS.md) or [繁體中文指南](docs/DEVELOPERS.zh-HK.md). Describe one behavior and a reproducible case. Keep unrelated changes separate.

- Target C# 7.3 and .NET Framework 4.8. The single AddOn file must compile in the NinjaScript Editor without injected symbols.
- Keep the Stage 2 engine span unchanged. Place pure logic above the end marker and UI changes below AccountRow. Use local WPF resources and add all four translations to [strings.json](i18n/strings.json).
- Add regression cases for the changed behavior. Run `python -B scripts/gen_lang.py` and `python -B scripts/progress.py` as needed, then run the [verification commands](docs/BUILD.md).
- Record the source and fixture hashes, test environment, exact pass, fail and skip counts, and remaining gaps. Keep the two historical evidence snapshots untouched.
- Use synthetic data. Omit vendor binaries, local settings, raw logs, account identifiers and credentials. See [community testing](docs/COMMUNITY-TESTING.md) for reporting guidance.

Contributions use the repository's [MIT license](LICENSE).
