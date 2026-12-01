<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
This README only; each text beside it is the licence it names, unchanged but for line wrapping.
-->
# Licence texts for the third-party notices

`THIRD-PARTY-NOTICES.md` and the Debian copyright file (`installer/linux/copyright`) reproduce the licence of every
third-party component Fathom ships. The packages state their licence as an SPDX expression in their `.nuspec` and carry
no text of it, so the texts are here, one file per SPDX identifier, and `ThirdPartyNoticesTests`
(`tests/Fathom.Snmp.Core.Tests`) renders both files from them and from what the release ships:

```bash
FATHOM_WRITE_NOTICES=1 dotnet test --project tests/Fathom.Snmp.Core.Tests
```

The test fails when a shipped component declares a licence that has no file here, naming it; add the text and render.

| File | Source |
| --- | --- |
| `Apache-2.0.txt` | <https://www.apache.org/licenses/LICENSE-2.0.txt>, unchanged |
| `BSD-3-Clause.txt` | [spdx/license-list-data@cc4fe1ac](https://github.com/spdx/license-list-data/blob/cc4fe1ac462bd3ad3c81a07234baf7d9541ee871/text/BSD-3-Clause.txt), without the copyright placeholder line |
| `MIT.txt` | [spdx/license-list-data@cc4fe1ac](https://github.com/spdx/license-list-data/blob/cc4fe1ac462bd3ad3c81a07234baf7d9541ee871/text/MIT.txt), without the title and the copyright placeholder line |
| `MIT-CMU.txt` | [spdx/license-list-data@cc4fe1ac](https://github.com/spdx/license-list-data/blob/cc4fe1ac462bd3ad3c81a07234baf7d9541ee871/text/MIT-CMU.txt), without the copyright placeholder line and the optional first paragraph |

Each component's copyright notice is its own (the `.nuspec`'s `copyright`), printed beside it, so the texts carry no
copyright line of their own. Apache-2.0 and MPL-2.0 are in every Debian system's `/usr/share/common-licenses`, so the
copyright file refers to those rather than repeating them.
