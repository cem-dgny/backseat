# Third-Party Notices

Backseat is licensed under the PolyForm Noncommercial License 1.0.0 (see
`LICENSE`). This file documents the third-party software, libraries, and
on-demand model weights that Backseat uses or downloads.

Backseat never bundles AI model weights or NVIDIA CUDA/cuDNN runtime libraries
in its repository or release zip. Model weights (and, when missing, cuDNN 9)
are downloaded on demand at runtime into `%LOCALAPPDATA%\game-copilot`. Each
downloaded item remains subject to its own license and terms below.

## .NET NuGet Packages

Versions are pinned centrally in `dotnet/Directory.Packages.props`.

| Package | Version | License | Upstream project |
| --- | --- | --- | --- |
| FlaUI.Core | 5.0.0 | MIT | https://github.com/FlaUI/FlaUI |
| FlaUI.UIA3 | 5.0.0 | MIT | https://github.com/FlaUI/FlaUI |
| KokoroSharp | 0.8.5 | MIT | https://github.com/Lyrcaxis/KokoroSharp |
| Microsoft.Extensions.DependencyInjection | 10.0.16 | MIT | https://github.com/dotnet/runtime |
| Microsoft.Extensions.Logging | 10.0.16 | MIT | https://github.com/dotnet/runtime |
| Microsoft.Extensions.Logging.Abstractions | 10.0.16 | MIT | https://github.com/dotnet/runtime |
| Microsoft.Extensions.Logging.Console | 10.0.16 | MIT | https://github.com/dotnet/runtime |
| Microsoft.ML.OnnxRuntime.Gpu | 1.32.0 | MIT | https://github.com/microsoft/onnxruntime |
| Microsoft.ML.Tokenizers | 3.0.0 | MIT | https://github.com/dotnet/machinelearning |
| Microsoft.NET.Test.Sdk | 18.13.0 | MIT | https://github.com/microsoft/vstest |
| NAudio | 3.4.0 | MIT | https://github.com/naudio/NAudio |
| System.Drawing.Common | 10.0.16 | MIT | https://github.com/dotnet/winforms |
| Tomlyn | 2.11.2 | BSD-2-Clause | https://github.com/xoofx/Tomlyn |
| Whisper.net | 1.9.1 | MIT | https://github.com/sandrohanea/whisper.net |
| Whisper.net.Runtime | 1.9.1 | MIT | https://github.com/sandrohanea/whisper.net |
| Whisper.net.Runtime.Cuda.Windows | 1.9.1 | MIT | https://github.com/sandrohanea/whisper.net |
| xunit | 2.9.3 | Apache-2.0 | https://github.com/xunit/xunit |
| xunit.runner.visualstudio | 4.0.2 | Apache-2.0 | https://github.com/xunit/visualstudio.xunit |

FlaUI, Microsoft.NET.Test.Sdk, xunit, and xunit.runner.visualstudio are used by
the test projects only and are not part of the application runtime.

### Transitive .NET packages

These packages are resolved transitively through the packages above or the .NET
10 runtime:

- MIT: `Microsoft.Extensions.AI.Abstractions` 10.2.0,
  `Microsoft.Extensions.Configuration` 10.0.16,
  `Microsoft.Extensions.Configuration.Abstractions` 10.0.16,
  `Microsoft.Extensions.Configuration.Binder` 10.0.16,
  `Microsoft.Extensions.DependencyInjection.Abstractions` 10.0.16,
  `Microsoft.Extensions.Logging.Configuration` 10.0.16,
  `Microsoft.Extensions.Options` 10.0.16,
  `Microsoft.Extensions.Options.ConfigurationExtensions` 10.0.16,
  `Microsoft.Extensions.Primitives` 10.0.16,
  `Microsoft.ML.OnnxRuntime.Gpu.Linux` 1.32.0,
  `Microsoft.ML.OnnxRuntime.Gpu.Windows` 1.32.0,
  `Microsoft.ML.OnnxRuntime.Managed` 1.32.0 (ONNX Runtime, https://github.com/microsoft/onnxruntime),
  `NAudio.Core` 3.4.0, `NAudio.Midi` 3.4.0, `NAudio.Wasapi` 3.4.0,
  `NAudio.WinMM` 3.4.0 (https://github.com/naudio/NAudio),
  `System.Numerics.Tensors` 9.0.5.
- Apache-2.0: `MisakiSharp` 2.2.0 (https://github.com/Lyrcaxis/MisakiSharp),
  `NumSharp` 0.30.0 (https://github.com/SciSharp/NumSharp),
  `xunit.abstractions` 2.0.3, `xunit.analyzers` 1.18.0, `xunit.assert` 2.9.3,
  `xunit.core` 2.9.3, `xunit.extensibility.core` 2.9.3,
  `xunit.extensibility.execution` 2.9.3.
- LGPL-2.0-or-later: `Silk.NET.OpenAL.Soft.Native` 1.23.1 (see OpenAL Soft
  below).

Full license texts for these NuGet packages are distributed inside each package
and are available at the upstream project links above.

## OpenAL Soft (LGPL-2.0-or-later)

- **Component**: `Silk.NET.OpenAL.Soft.Native` 1.23.1, which supplies the
  dynamically loaded `soft_oal.dll` native library on Windows x64. It is pulled
  in transitively by `KokoroSharp` 0.8.5.
- **License**: LGPL-2.0-or-later (GNU Lesser General Public License, version 2.0
  or later).
- **Upstream source**: OpenAL Soft, https://github.com/kcat/openal-soft
- **NuGet packaging**: Silk.NET, https://github.com/dotnet/Silk.NET
- **Dynamic linking**: Backseat loads `soft_oal.dll` dynamically at runtime
  through the Silk.NET OpenAL bindings. Users may replace the `soft_oal.dll` file
  placed in the application folder with any compatible build of OpenAL Soft that
  they choose, including a modified build compiled from the upstream source, and
  relink the application against it. Backseat does not modify, statically link,
  or restrict replacement of `soft_oal.dll`.

## Downloaded / On-Demand AI Models

### Kokoro-82M (Apache-2.0)

- **Model**: Kokoro-82M, Apache-2.0.
- **Upstream**: https://huggingface.co/hexgrad/Kokoro-82M
- **ONNX export and voice files**: `thewh1teagle/kokoro-onnx`
  (https://github.com/thewh1teagle/kokoro-onnx); Backseat downloads
  `kokoro-v1.0.onnx` and `voices-v1.0.bin` from its `model-files-v1.0` release
  into `%LOCALAPPDATA%\game-copilot\models\kokoro`.
- **Runtime use**: Kokoro TTS through `KokoroSharp` (MIT) and
  `Microsoft.ML.OnnxRuntime.Gpu` (MIT). Model weights are not bundled with
  Backseat.

### Kyutai Pocket TTS (CC BY 4.0)

- **Weights**: Kyutai Pocket TTS, `kyutai/pocket-tts-without-voice-cloning`
  (https://huggingface.co/kyutai/pocket-tts-without-voice-cloning), licensed
  under Creative Commons Attribution 4.0 International (CC BY 4.0),
  https://creativecommons.org/licenses/by/4.0/.
- **ONNX conversion**: `KevinAHM/pocket-tts-onnx`
  (https://huggingface.co/KevinAHM/pocket-tts-onnx), CC BY 4.0.
- **Curated built-in voices**: Alba MacKenna, Unmute Voice Donation (CC0 1.0),
  and CSTR VCTK (CC BY 4.0). Backseat includes only curated CC0 1.0 and CC BY 4.0
  voices and excludes any CC BY-NC voices.
- **Attribution**: Kyutai Pocket TTS and KevinAHM/pocket-tts-onnx (CC BY 4.0),
  with voice contributions from Alba MacKenna, Unmute Voice Donation (CC0 1.0),
  and CSTR VCTK (CC BY 4.0). No endorsement by these authors is implied.
- **Use restrictions**: Kyutai's prohibited-use policy applies. Do not use the
  voice for non-consensual impersonation or for unlawful or deceptive purposes.
- **Runtime use**: Backseat downloads the INT8 ONNX core files and the selected
  voice on demand into
  `%LOCALAPPDATA%\game-copilot\models\pocket-tts\english_2026-04`. Model weights
  are not bundled with Backseat.

### Supertone Supertonic 3 (BigScience OpenRAIL-M)

- **Provider**: Supertone Inc.
- **Model weights and voice styles**: `Supertone/supertonic-3` on Hugging Face,
  with the archived mirror `supertone-oss-archive/supertonic-3`. Reference code
  is archived at `supertone-inc/supertonic`.
- **License**: The model weights are released under the **BigScience OpenRAIL-M**
  license (copyright 2026 Supertone Inc.), which includes Attachment A
  use-based restrictions. Reference code examples are MIT.
- **Restrictions**: OpenRAIL-M requires downstream users to pass through the
  Attachment A use-based restrictions. These include no unlawful use, no
  exploitation of minors, no harmful misinformation, no defamation or
  harassment, no non-consensual impersonation or deepfakes, no fully automated
  legal or medical decisions, no harmful discrimination, and no justice or
  law-enforcement profiling, among the other listed restrictions. Do not remove
  or circumvent these restrictions.
- **Notice handling**: Backseat downloads the OpenRAIL-M `LICENSE` file alongside
  the cached ONNX files into `%LOCALAPPDATA%\game-copilot\models\supertonic-3`
  and never bundles the weights with Backseat.

### Silero VAD (MIT)

- **Model**: Silero VAD v5 (`silero_vad.onnx`), MIT license.
- **Upstream**: https://github.com/snakers4/silero-vad (tag `v5.1.2`).
- **Runtime use**: Backseat downloads the roughly 2 MB ONNX model on demand into
  `%LOCALAPPDATA%\game-copilot\models\vad\silero_vad.onnx`. The model is not
  bundled with Backseat.

### OpenAI Whisper and whisper.cpp (MIT)

- **Speech recognition model**: OpenAI Whisper, MIT license
  (https://github.com/openai/whisper).
- **GGML runtime**: whisper.cpp, MIT license
  (https://github.com/ggml-org/whisper.cpp; also published under
  `ggerganov/whisper.cpp`). The `Whisper.net` and `Whisper.net.Runtime*`
  packages (MIT) wrap this runtime.
- **Model file**: Backseat downloads the `large-v3-turbo-q5_0` GGML model from
  `https://huggingface.co/ggerganov/whisper.cpp` on demand into
  `%LOCALAPPDATA%\game-copilot\models\whisper`. Model weights are not bundled
  with Backseat.

## NVIDIA CUDA and cuDNN Runtime Libraries (Optional GPU Acceleration)

GPU acceleration is optional. STT and TTS can run on CPU, and the CPU-only voice
engines (Kyutai Pocket TTS and Supertonic 3) never use CUDA or cuDNN.

- **CUDA runtime**: The CUDA 13 runtime libraries (`cudart64_13.dll`,
  `cublas64_13.dll`, `cublasLt64_13.dll`) are resolved from the application
  folder, `CUDA_PATH`, or `PATH`, and normally come from a local NVIDIA CUDA 13
  Toolkit installation. They are not licensed under Backseat's license.
- **cuDNN 9**: When Kokoro TTS uses CUDA and cuDNN 9 is missing, Backseat
  downloads NVIDIA's public cuDNN 9.29.0.40 CUDA 13 redistributable archive on
  demand into `%LOCALAPPDATA%\game-copilot\runtime\cudnn9-cuda13`. Users may also
  install cuDNN 9 themselves.
- **Terms**: NVIDIA CUDA Toolkit, cuDNN, and the redistributable libraries are
  governed by NVIDIA's End User License Agreement and cuDNN Software License
  Agreement. Use of those libraries is subject to NVIDIA's terms, and NVIDIA,
  CUDA, and cuDNN are trademarks of NVIDIA Corporation. The CUDA-enabled native
  binaries inside `Microsoft.ML.OnnxRuntime.Gpu` and
  `Whisper.net.Runtime.Cuda.Windows` load these NVIDIA runtime libraries at
  runtime.
