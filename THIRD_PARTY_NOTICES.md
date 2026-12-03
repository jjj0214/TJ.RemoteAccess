# Third-party notices

## TightVNC GPL source (when imported)

Upstream: https://www.tightvnc.com/

Source: https://www.tightvnc.com/download/2.8.90/tightvnc-2.8.90-src-gpl.zip

Pinned SHA-256: `f3f76393a5865e1f1919c78c3eb43b9c937cf738927c2bfc920ecbd3913b061c`

TightVNC copyright notices and GPL license headers remain in the imported sources. Importing source does not imply the current prototype ships the derived server or viewer. Before any binary release, build an SBOM and review all bundled third-party components (zlib, libjpeg and others), their licenses and the complete corresponding source/build instructions.

## Pion WebRTC direct P2P carrier

Source: https://github.com/pion/webrtc
Module: github.com/pion/webrtc/v4, v4.2.29 (MIT).

The Compact Installer build resolves and verifies the Go module graph, records go.mod/go.sum and packages the corresponding vendor sources and license files with the carrier. The Go toolchain and all linked dependencies must also be covered by the distribution notices. Review the resolved dependency licenses, SBOM and corresponding sources before binary distribution. Go dependency resolution and carrier build have not yet been verified in this development environment.
