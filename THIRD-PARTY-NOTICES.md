# Third-party notices

talkto is built on the work of others. Nothing here is redistributed with the app except what is marked "ships".

| Component | Use | Licence |
|---|---|---|
| KittenML multimodal.cpp (engine) | Local speech-to-text server. Ships as `multimodal.exe`, `multimodal-server.exe` and a runner. | Apache-2.0 |
| llama.cpp / ggml (inside the engine runner) | Inference. Ships inside the runner. | MIT |
| Windows App SDK / WinUI 3 | UI. Ships (self-contained). | MIT / Microsoft licence terms |
| NAudio | Microphone capture. Ships. | MIT |
| Microsoft.Data.Sqlite | History and notes storage. Ships. | MIT |
| CsWin32, CommunityToolkit.Mvvm | Build-time and small helpers. | MIT |

## Speech models (not shipped)

The app does not include any model weights. You download them from inside the app (from Hugging Face, through the engine). Each model has its own licence, which the Models page shows as published by its authors. At the time of writing, only Kitten ASR Small Enhanced states an explicit licence (Apache-2.0); Kitten ASR Tiny and Medium Enhanced state none. Read a model's page before relying on it for anything commercial.

## Inspiration

The glass orb on the Notes page is an original renderer. It was inspired by the "Crystalized Ball" animation by David Haz on React Bits (https://reactbits.dev/animations/crystalized-ball). No React Bits code is included; that project is MIT with the Commons Clause, which does not allow redistributing a ported version.

The note card colours follow the idiom of Google Keep (a set of pastel card colours with dark variants). talkto is not affiliated with Google.

| ComputeSharp.WinUI | Draws the orb on the GPU. Ships. | MIT |
