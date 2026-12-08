# NovaEccPro - Claude Code Instructions

## Project Summary
A .NET 10 application for External Call Control (ECC) targeting Cisco Unified Communications Manager (CUCM). Features caller-name display and call control capabilities.

## Key Directories
- `NovaEccPro/` - Main C# project source
- `NovaEccPro.Tests/` - Test project with 97 passing tests
- `README.md` - Project documentation (recently enhanced with Donation section)

## Development Commands
```bash
# Build in Release mode (0 errors, 0 warnings expected)
dotnet build ./NovaEccPro/NovaEccPro.csproj -c Release

# Run test suite (97/97 must pass)
dotnet test ./NovaEccPro.Tests -c Release
```

## Recent Updates (as of conversation)
- README.md fully replaced with NovaEccPro/README.md content
- Donation section added with:
  - USDT (Tether) BEP20: `0xe67ba4827fbd92e160f8aec8ee18f1dc63443fbc` (min 0.01)
  - TRX (Tron) TRC20: `TSRrvhGgAdE2K3hyCvV4RqTgxjPLiJGz1c` (min 0.03)
- "Other methods" (PayPal · [Crypto Wallet] · [Other Methods]) removed from Donate section
- All changes committed: `a548139` and pushed to `origin/main`

## Open Source Recommendations
Consider adding these files to your repo (via GitHub community settings):
- `CODE_OF_CONDUCT.md` - Contributor guidelines
- `CONTRIBUTING.md` - How to build, test, and submit PRs
- `LICENSE` - Software license (MIT recommended for .NET projects)

## GitHub Repository
- Owner: Shahabs2004
- Name: NovaEccPro
- URL: https://github.com/Shahabs2004/NovaEccPro
- Branch: main (only branch)