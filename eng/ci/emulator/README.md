# Android emulator proof

The required CI job uses a disposable Ubuntu runner with KVM, a clean API 35 x86_64 image (revision 2) and a pinned emulator. It builds a permission-free APK and the candidate CLI at the checked-out revision. The emulator has its own ADB selector. No self-hosted devices or signing secrets are used.

Each of ten trials force-stops and relaunches the fixture on the same boot. Luotsi must tap READY, find CONFIRMED and capture the resulting UI state, screenshot and timeline. An eleventh trial asks for IMPOSSIBLE. Only the expected timeout at the named step counts. The emulator then shuts down before the CLI generates, checks and opens every packet in dry-run mode.

The job uploads only `emulator-proof.json`. Check the phase, CLI and emulator versions, timings, observed actions, screenshot digests and failed step. Raw logs, UI dumps, screenshots and signing material remain on the disposable runner. A missing report or incomplete trial count is inconclusive.

For repeatability, report unexpected outcomes divided by attempted positive trials and list infrastructure failures separately. The ten trials share one boot. They measure app interaction repeatability on one emulator image. Physical hardware and independent cold boots need separate evidence.
