# Third-party notices and license scope

The root [MIT License](LICENSE) applies only to original project source code
and written documentation that Bruno Capuano is authorized to license. It does
not replace notices in third-party files, grant rights to artwork or audio, or
grant trademark rights. A file-specific notice or upstream license continues
to govern the material it covers.

This page records the current source references, not a complete binary
software bill of materials or distribution-compliance determination.

## Dependencies and upstream notices

Dependencies are referenced by the manifests and restored from their upstream
sources. Their licenses remain separate from this project's MIT license.
Preserve the applicable upstream license, copyright, NOTICE, and bundled
third-party notices when redistributing covered source or binaries.

- The .NET console uses Spectre.Console 0.57.2. See its
  [upstream MIT license](https://github.com/spectreconsole/spectre.console/blob/main/LICENSE.md)
  and [`StackChan.ConsoleDemo.csproj`](src/RobotClient/StackChan.ConsoleDemo/StackChan.ConsoleDemo.csproj).
- The Windows serial-port sample references System.Management 10.0.13 using
  a file-based package directive. See the
  [NuGet package](https://www.nuget.org/packages/System.Management/10.0.13).
  The package declares MIT and includes its own
  `THIRD-PARTY-NOTICES.TXT`; retain that attachment when redistributing the
  package or covered binary output. This repository does not bundle the NuGet
  package.
- Firmware dependency versions are listed in the
  [Episode 01 PlatformIO manifest](src/firmware/usb-avatar/platformio.ini)
  and the [Episode 02 PlatformIO manifest](episodes/episode-2/firmware/usb-avatar/platformio.ini).
  These include M5Unified, M5GFX, StackChan-BSP, and other M5Stack libraries.
  Their upstream licenses and notices apply to their own code and resources;
  a top-level MIT license does not make every transitive component MIT.
- The firmware manifests declare IRremoteESP8266 2.9.0 and also exclude it
  with `lib_ignore`. Its
  [root license](https://github.com/crankyoldgit/IRremoteESP8266/blob/v2.9.0/LICENSE.txt)
  says LGPL-2.1, while its
  [header](https://github.com/crankyoldgit/IRremoteESP8266/blob/v2.9.0/src/IRremoteESP8266.h)
  contains GPL wording. This discrepancy is not resolved here. Do not treat
  the declaration as proof that it is linked into a build, or treat the
  exclusion as resolving source redistribution obligations. Review the exact
  files and linkage before distributing a firmware output.
- M5GFX contains or references graphics utilities and fonts with
  resource-specific terms. The firmware uses Font0 and Font2; Font0 carries
  an Adafruit BSD-2-Clause-style notice, and the M5GFX documentation identifies
  separate terms for Font2. See the
  [GFXFF font license](https://github.com/m5stack/M5GFX/blob/0.2.34/src/lgfx/Fonts/GFXFF/license.txt)
  and [M5GFX 0.2.34 README](https://github.com/m5stack/M5GFX/blob/0.2.34/README.md),
  which identifies separate Bodmer terms for Font2.
  Review the selected font and utility notices before distributing source
  that includes them or compiled firmware containing them. This repository
  grants no separate license for font resources.
- Espressif, Arduino-ESP32, PlatformIO, Python build tools, and other
  transitive firmware components retain their own version-specific terms.
  Review the resolved package and component notices for any distributed
  firmware; an umbrella platform license does not replace component notices.

## Artwork, audio, fonts, and trademarks

- The root MIT license does not cover artwork or other media. In particular,
  redistribution rights for the concept illustration in `docs/images/` and
  provisional avatar artwork under `src/firmware/assets/avatar/` have not
  been verified. Their presence in this repository is not permission to
  reuse or redistribute them.
- No audio binaries are included in the public sample. Expected filenames or
  references in source do not grant rights to audio recordings.
- CSS font-family names do not distribute font software. Any separately
  bundled or compiled font resource remains subject to its own terms.
- Microsoft, .NET, GitHub, GitHub Copilot, M5Stack, and StackChan names,
  logos, characters, product images, and other marks belong to their
  respective owners. This repository's license grants no trademark,
  endorsement, or co-branding rights. M5Stack/StackChan libraries and
  resources also retain their own licenses. Use of a name to identify a
  product does not imply affiliation.

Do not infer that a dependency license applies to project artwork, audio,
compiled assets, or trademarks. Rights and distribution requirements for
specific third-party or media files must be checked before redistributing
those files or a binary that contains them.
