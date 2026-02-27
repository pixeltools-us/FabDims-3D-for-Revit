# FabDims 3D for Revit

Free, open-source 3D dimensioning for MEP fabrication spools in Revit.

## What It Does

FabDims 3D eliminates the work-plane friction that makes 3D dimensioning painful for fabrication detailers. Instead of manually setting and aligning work planes before each dimension, the tool reads the fabrication part's connector coordinate system and sets the active work plane automatically — then activates Revit's native Aligned Dimension command so you place dimensions as normal.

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

TBD — free and open source. License to be determined before first release.

---

Copyright (c) 2026 Pixeltools / [pixeltools.us](https://pixeltools.us)
