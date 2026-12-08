# NovaEccPro - Agent Instructions

## Project Overview
NovaEccPro is a .NET 10 application for External Call Control (ECC) related to Cisco Unified Communications Manager (CUCM). It provides caller-name lookup and call control functionality.

## Project Structure
```
NovaEccPro/
  NovaEccPro/          # Main project source code
  NovaEccPro.Tests/    # Test project
  README.md            # Project documentation (recently updated with Donate section)
```

## Build & Test Commands
```bash
# Build the project
dotnet build ./NovaEccPro/NovaEccPro.csproj -c Release

# Run all tests
dotnet test ./NovaEccPro.Tests -c Release
# Expected: 97/97 passed
```

## Recent Changes
- README.md was replaced with NovaEccPro/README.md content
- Donate section updated with USDT (BEP20) and TRX (TRC20) wallet addresses
- "Other methods" subsection removed from Donate section
- All changes committed and pushed to origin/main

## Git Information
- Default branch: `main`
- Recent commits related to README and donation section
- Repo: https://github.com/Shahabs2004/NovaEccPro

## Agent Guidelines
- Follow existing .NET project conventions
- Maintain test coverage (97/97 tests passing)
- Update README when making user-visible changes
- Do not commit to main without user request (or follow established pattern)
- Preserve the Donate section structure with cryptocurrency wallet addresses