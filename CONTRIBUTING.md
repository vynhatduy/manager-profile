# Contributing to ManagerProfile

Thanks for your interest in ManagerProfile — a free, open-source, local-first antidetect browser profile manager. Contributions of all sizes are welcome: bug reports, documentation fixes, translations, and code.

> 🇻🇳 Tiếng Việt: cảm ơn bạn đã quan tâm tới ManagerProfile. Mọi đóng góp đều được chào đón — báo lỗi, sửa tài liệu, dịch thuật và code. Quy trình bên dưới áp dụng cho cả hai ngôn ngữ; bạn có thể mở issue/PR bằng tiếng Việt hoặc tiếng Anh.

## Before you start

- Search [existing issues](https://github.com/vynhatduy/manager-profile/issues) to avoid duplicates.
- For questions and ideas, use [Discussions](https://github.com/vynhatduy/manager-profile/discussions) instead of issues.
- For security vulnerabilities, **do not** open a public issue — see [SECURITY.md](SECURITY.md).
- Read the [Wiki](https://github.com/vynhatduy/manager-profile/wiki) and the docs in [`docs/en`](docs/en) / [`docs/vi`](docs/vi).

## Development setup

ManagerProfile is .NET 8 + Avalonia UI 11 + SQLite, organized as a modular monolith of 9 projects. The project builds in Docker so no host .NET SDK is required; with the SDK installed, the same commands work directly:

```bash
dotnet build ManagerProfile.sln -c Release -warnaserror
dotnet test ManagerProfile.sln -c Release --no-build
```

Warnings are treated as errors: a clean build is **0 warnings, 0 errors**, and the full test suite must pass. Architecture and conventions: [`docs/en/ARCHITECTURE_AND_DEV.md`](docs/en/ARCHITECTURE_AND_DEV.md).

## Making a change

1. Fork the repo and create a feature branch from `main` (e.g. `feat/profile-import`, `fix/proxy-rotate`).
2. Keep changes focused; add or update tests for behavior changes.
3. Update `docs/CHANGELOG.md` (Keep a Changelog format) and the bilingual docs (`docs/en` **and** `docs/vi`) when behavior or UI text changes.
4. Run the build and full test suite locally.
5. Open a pull request to `main` and fill in the PR template.

## Pull request rules

- Direct pushes to `main` are blocked; everything lands through a PR.
- CI (**Build & test (.NET 8)**) must pass, your branch must be up to date with `main`, and all review conversations must be resolved before merging.
- The maintainer reviews and merges; please don't merge your own PR unless asked.

## Code of conduct

Participation is governed by our [Code of Conduct](CODE_OF_CONDUCT.md). Be kind, assume good faith, and keep discussions technical.

## License

By contributing, you agree that your contributions are licensed under the [Apache License 2.0](LICENSE).
