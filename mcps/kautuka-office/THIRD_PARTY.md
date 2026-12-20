# Kautuka Office dependency review

The source-only MCPB contains Kautuka code under Apache-2.0, its LICENSE and NOTICE, manifests, documentation and third-party notices. It does not bundle third-party binaries, fonts, wheels or standalone templates. Kautuka installs Python packages into the managed image through its configured package proxy. The [MCPB manifest](https://github.com/modelcontextprotocol/mcpb/blob/main/MANIFEST.md) uses the uv server type. The [MCP Python SDK](https://pypi.org/project/mcp/1.30.0/) handles stdio, protocol negotiation, schema validation and cancellation.

The runtime dependencies below may be used without fees. Preserve [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt) with the package. It contains the notices and license texts provided by the upstream wheels. The component list was checked against the Linux CPython dependency set from `uv export --frozen --no-dev --no-emit-project`. For the original dependencies excluding the two rendering packages the universal or Linux x86-64 and arm64 wheel downloads were checked against SHA-256 digests in `uv.lock`. Their distribution metadata license files agreed across both targets. Test-only extras and Windows-only bindings are outside the Linux image.

| Package and source | Version | Wheel license |
| --- | --- | --- |
| [oxidocs](https://pypi.org/project/oxidocs/0.9.0.post4/) | 0.9.0.post4 | MPL-2.0 AND OFL-1.1 AND (MIT OR Apache-2.0) |
| [pypdfium2](https://pypi.org/project/pypdfium2/5.15.2/) | 5.15.2 | Apache-2.0 or BSD-3-Clause with PDFium dependency notices |
| [annotated-types](https://pypi.org/project/annotated-types/0.8.0/) | 0.8.0 | MIT |
| [anyio](https://pypi.org/project/anyio/4.16.0/) | 4.16.0 | MIT |
| [attrs](https://pypi.org/project/attrs/26.1.0/) | 26.1.0 | MIT |
| [certifi](https://pypi.org/project/certifi/2026.11.20/) | 2026.11.20 | MPL-2.0 |
| [cffi](https://pypi.org/project/cffi/2.1.1/) | 2.1.1 | MIT-0 |
| [click](https://pypi.org/project/click/8.5.1/) | 8.5.1 | BSD-3-Clause |
| [cryptography](https://pypi.org/project/cryptography/51.0.1/) | 51.0.1 | Apache-2.0 OR BSD-3-Clause |
| [h11](https://pypi.org/project/h11/0.16.0/) | 0.16.0 | MIT |
| [httpcore](https://pypi.org/project/httpcore/1.0.9/) | 1.0.9 | BSD-3-Clause |
| [httpx](https://pypi.org/project/httpx/0.29.0/) | 0.29.0 | BSD-3-Clause |
| [httpx-sse](https://pypi.org/project/httpx-sse/0.4.3/) | 0.4.3 | MIT |
| [idna](https://pypi.org/project/idna/3.22/) | 3.22 | BSD-3-Clause |
| [jsonschema](https://pypi.org/project/jsonschema/4.26.0/) | 4.26.0 | MIT |
| [jsonschema-specifications](https://pypi.org/project/jsonschema-specifications/2025.9.1/) | 2025.9.1 | MIT |
| [lxml](https://pypi.org/project/lxml/6.1.1/) | 6.1.1 | BSD-3-Clause |
| [mcp](https://pypi.org/project/mcp/1.30.0/) | 1.30.0 | MIT |
| [pillow](https://pypi.org/project/pillow/12.3.0/) | 12.3.0 | MIT-CMU |
| [pycparser](https://pypi.org/project/pycparser/3.12/) | 3.12 | BSD-3-Clause |
| [pydantic](https://pypi.org/project/pydantic/2.14.4/) | 2.14.4 | MIT |
| [pydantic-core](https://pypi.org/project/pydantic-core/2.50.5/) | 2.50.5 | MIT |
| [pydantic-settings](https://pypi.org/project/pydantic-settings/2.16.4/) | 2.16.4 | MIT |
| [pyjwt](https://pypi.org/project/pyjwt/2.15.1/) | 2.15.1 | MIT |
| [pypdf](https://pypi.org/project/pypdf/6.21.4/) | 6.21.4 | BSD-3-Clause |
| [python-docx](https://pypi.org/project/python-docx/1.2.0/) | 1.2.0 | MIT |
| [python-dotenv](https://pypi.org/project/python-dotenv/1.2.4/) | 1.2.4 | BSD-3-Clause |
| [python-multipart](https://pypi.org/project/python-multipart/0.0.34/) | 0.0.34 | Apache-2.0 |
| [python-pptx](https://pypi.org/project/python-pptx/1.0.2/) | 1.0.2 | MIT |
| [referencing](https://pypi.org/project/referencing/0.37.0/) | 0.37.0 | MIT |
| [rpds-py](https://pypi.org/project/rpds-py/2026.9.1/) | 2026.9.1 | MIT |
| [sse-starlette](https://pypi.org/project/sse-starlette/3.7.2/) | 3.7.2 | BSD-3-Clause |
| [starlette](https://pypi.org/project/starlette/1.10.0/) | 1.10.0 | BSD-3-Clause |
| [typing-extensions](https://pypi.org/project/typing-extensions/4.16.0/) | 4.16.0 | PSF-2.0 |
| [typing-inspection](https://pypi.org/project/typing-inspection/0.4.5/) | 0.4.5 | MIT |
| [uvicorn](https://pypi.org/project/uvicorn/0.56.0/) | 0.56.0 | BSD-3-Clause |
| [xlsxwriter](https://pypi.org/project/xlsxwriter/3.2.9/) | 3.2.9 | BSD-2-Clause |

## Distribution boundaries and attribution

The MIT, BSD, MIT-CMU, PSF and Apache licenses permit royalty-free use and redistribution with their notices and applicable conditions. Select the Apache-2.0 option for cryptography. Keep certifi unchanged and available separately under [MPL 2.0](https://mozilla.org/MPL/2.0/) with its [corresponding source](https://pypi.org/project/certifi/2026.11.20/#files). The wheels retain their own license files on installation. Redistribution of the populated runtime image would require a separate inventory of that exact image, native libraries and applicable sources.

Blank Word and PowerPoint files use the packages' own default templates under their respective [python-docx](https://github.com/python-openxml/python-docx/blob/master/LICENSE) and [python-pptx](https://github.com/scanny/python-pptx/blob/master/LICENSE) MIT terms. No additional template is distributed. Office font families are references to fonts on the reader's device. PDF creation references built-in PDF fonts. User-supplied images, files and themes remain user material.

The preview worker uses the locked Linux wheels of oxidocs and pypdfium2. Preserve their installed license directories and native dependency notices when distributing built images. The [Oxi source](https://github.com/Ryujiyasu/oxi) includes the renderer. The source bundle contains no compiled renderer or fonts.

Portions of the Pillow wheel use the FreeType Project (www.freetype.org). This software is based in part on the work of the Independent JPEG Group. The wheel also includes code from XZ Utils. For detailed credits and additional native component terms, see the Pillow and lxml sections of the notices.

CPython and uv are supplied by the existing Kautuka sandbox. Hatchling 1.30.1 (MIT) builds the Python package. Tests use pytest 9.0.3 (MIT) and openpyxl 3.1.5 (MIT). None of these tools are shipped inside this archive.
