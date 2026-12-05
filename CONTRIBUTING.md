# Contributing to NovaEccPro

Thank you for considering contributing to NovaEccPro! This guide explains how you can help.

## Project Overview
NovaEccPro is a .NET application for External Call Control (ECC) related to Cisco Unified Communications Manager (CUCM). It provides caller-name lookup and call control functionality.

## Development Setup

### Prerequisites
- .NET SDK (compatible with the project's target framework)
- Git

### Building the Project
```bash
# Build in Release mode
dotnet build ./NovaEccPro/NovaEccPro.csproj -c Release

# Expected: 0 errors, 0 warnings
```

### Running Tests
```bash
# Run all tests
dotnet test ./NovaEccPro.Tests -c Release

# Expected: 97/97 tests passing
```

## How to Contribute

### 1. Fork the Repository
- Go to https://github.com/Shahabs2004/NovaEccPro
- Click **Fork** to create your own copy

### 2. Create a Branch
```bash
git checkout -b feature/your-feature-name
# or
git checkout -b bugfix/your-bug-fix-name
```

### 3. Make Your Changes
- Follow existing code style and conventions
- Update README.md if user-visible changes are made
- Add or update tests for new functionality
- Ensure all tests pass (`dotnet test ./NovaEccPro.Tests -c Release`)

### 4. Commit Your Changes
```bash
git add .
git commit -m "Description of your change"

# Do not commit to main without request (follow project convention)
# Generated with Codebuff 🤖
# Co-Authored-By: Codebuff <noreply@codebuff.com>
```

### 5. Push and Submit PR
```bash
git push origin feature/your-feature-name
```
- Go to your fork on GitHub
- Click **New Pull Request**
- Fill in the PR template
- Describe what your change does and why

## Code Guidelines
- C# code should follow standard .NET conventions
- Keep changes focused and minimal
- Update documentation (README.md) for user-visible changes
- Ensure all tests pass before submitting

## Report Issues
- Use the [GitHub Issues](https://github.com/Shahabs2004/NovaEccPro/issues) tracker
- Include: steps to reproduce, expected behavior, actual behavior
- Check existing issues before creating new ones

## License
By contributing to NovaEccPro, you agree that your contributions will be licensed under the [MIT License](LICENSE) that covers the project.