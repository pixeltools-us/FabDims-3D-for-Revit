# FabDims 3D for Revit

![GitHub Release](https://img.shields.io/github/v/release/pixeltools-us/FabDims-3D-for-Revit?style=flat-square)
![License](https://img.shields.io/github/license/pixeltools-us/FabDims-3D-for-Revit?style=flat-square)
![Revit](https://img.shields.io/badge/Revit-2024%20%7C%202025%20%7C%202026-blue?style=flat-square)
![.NET](https://img.shields.io/badge/.NET_Framework_4.8_%7C_.NET_8-purple?style=flat-square)

Free, open-source 3D dimensioning for MEP fabrication spools in Revit.

## What It Does

Revit has no native way to dimension fabrication parts in 3D views. FabDims 3D fixes that. It reads the connector coordinate system from each fabrication fitting, sets the correct work plane automatically, and activates Revit's native Aligned Dimension command — so you can place accurate dimensions in 3D without ever touching a work plane manually.

**Phase 0 (current):** Work-plane control mode — click a fabrication part, toggle plane orientation, place native Revit dimensions.

**Future phases:** Connectivity learning (read spool topology) and recipe automation (auto-plan dimension sets for repeating spool patterns).

## Supported Versions

- Revit 2024
- Revit 2025
- Revit 2026

## Status

**Pre-release — in active development.**

## Building from Source

```bash
# Debug build for Revit 2024
dotnet build FabDims3D/FabDims3D.csproj -c "Debug.R24" -p:Platform=x64

# Debug build for Revit 2026
dotnet build FabDims3D/FabDims3D.csproj -c "Debug.R26" -p:Platform=x64
```

**Requires:**
- .NET SDK 8.0+
- Revit 2024, 2025, or 2026 installed locally (for RevitAPI.dll references)
- [Pixeltools.Shared](https://github.com/pixeltools-us) — shared component library (sibling repo)

## Contributing

This is a solo developer project in early development. Watch the repo for updates. Issues and feedback welcome.

## Website

[https://pixeltools.us](https://pixeltools.us)

## Support

- Email: [support@pixeltools.us](mailto:support@pixeltools.us)
- Issues: [GitHub Issues](https://github.com/pixeltools-us/FabDims-3D-for-Revit/issues)

## Privacy

FabDims 3D does not collect, transmit, or store any personal data. See the [Privacy Policy](https://pixeltools.us/privacy.html) for details.

## License

This project is licensed under the [GNU General Public License v3.0](LICENSE).

You are free to use, modify, and distribute this software under the terms of GPL v3. See the [LICENSE](LICENSE) file for full details.

A separately licensed paid version with additional features is available on the [Autodesk App Store](https://apps.autodesk.com).

---

Copyright (c) 2026 Pixeltools / [pixeltools.us](https://pixeltools.us)
