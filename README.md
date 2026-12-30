# PressPlay

A video editor for journalists: short news packages, from the step outline to the file that airs, in one Windows program.

It began as a master's thesis at Universidad Rey Juan Carlos, *PressPlay: Un editor de vídeo simplificado para periodistas*. The [paper](PressPlay_%20Un%20editor%20de%20vi%CC%81deo%20simplificado%20para%20periodistas.Rev-060625_A.docx-1.pdf) (in Spanish) explains why it exists and how it was tested.

Website: <https://teamvariousartists.com/>

![Main window](docs/images/main.png)

## What it does

**Step outline**
- Blocks, numbered rows, planned and actual times, on-air clock, out words, status, and the script under the table.
- Knows when the story runs over or under its target, and how long each text takes to read.
- Excel (with working formulas) and PDF, both ways: it also reads spreadsheets, CSV and scripts written elsewhere (`VO:`, `SOT:`, `OFF:`, `TOTAL:`…).

![Step outline](docs/images/outline.png)

**Editing**
- As many picture, graphics and sound tracks as needed, with one-key trims, ripple edits, linked sound, speed changes and keyframes.
- *Remove pauses* tightens an interview by itself. Dissolves and other transitions can be dropped on any cut.
- Large or heavy files get a light copy for editing. Exports always use the original.

**Pictures and sound**
- Colour correction and looks, chroma key that finds the backdrop by itself, and blurs that follow a face.
- Voice disguise, EBU R128 loudness, music that ducks under the voice, repair of files with sound on one side only.

**Graphics and captions**
- Names, headlines, locations, tickers, quotes and credits in the colours of the station, plus a title editor for everything else.
- Captions with reading-speed checks. SRT and VTT in and out, and captions placed from the script.

![Title editor](docs/images/title.png)

**Recording**
- Voice-over straight to the timeline, camera with the script on screen, and a teleprompter that can be mirrored.

**Checks**
- *Preflight check* warns about missing permissions, embargoes, exposed faces or voices, unverified facts, missing credits, black gaps and flash frames.
- *Verify file* shows where a clip comes from: date, place, device, editing software and SHA-256.

**Export**
- Several destinations at once: web, YouTube, vertical, square, TV playout (XDCAM MXF), DVB-T2, messaging apps, radio, podcast, ProRes master, or your own presets.
- On the graphics card (NVENC, Quick Sync, AMF or Media Foundation) or on the processor, with any encoder that your ffmpeg has. Each one is tested before it is offered.

![Export](docs/images/export.png)

## Requirements

- Windows 10 or 11, 64 bits
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0), or the SDK to build it
- [FFmpeg](https://ffmpeg.org/download.html): `ffmpeg.exe` and `ffprobe.exe` on the `PATH`, in an `ffmpeg` folder next to the program, in `C:\ffmpeg`, or wherever you say in Preferences

## Build

```powershell
dotnet run --project PressPlay -c Release
```

To take it to a computer without .NET:

```powershell
dotnet publish PressPlay/PressPlay.csproj -c Release -r win-x64 --self-contained -o publish
```

Press <kbd>F1</kbd> in the program for the keyboard shortcuts.

**Portable copy.** Make a folder called `PressPlay Data` next to `PressPlay.exe`, and settings, autosaves and caches stay there instead of in the user's profile. Handy for classrooms.

## Tests

```powershell
dotnet test
```

They never use the microphone, the camera, the speakers or your settings. Those that need ffmpeg are skipped if it isn't installed.

| Variable | What it does |
| --- | --- |
| `PRESSPLAY_SOUND_CARD=1` | Adds the test of the sound card's clock, which plays silence |
| `PRESSPLAY_LEGACY=<folder>` | Opens every 0.x project in that folder |
| `PRESSPLAY_SILENT=1` | The program itself never makes a sound |
| `PRESSPLAY_DATA=<folder>` | Uses that folder for settings and caches |

## Project files

A `.ppproj` is JSON inside a versioned container, compressed with Brotli and with a checksum for each section ([ProjectCodec.cs](PressPlay/Serialization/ProjectCodec.cs)). Projects and titles from versions 0.x still open.

*File → Collect project files* copies a project with all its media to a folder or a ZIP that opens on any computer.

## Code

| Folder | What is in it |
| --- | --- |
| `Models` | The project: tracks, clips, graphics, outline |
| `Editing` | What can be done to it, undo steps, preflight |
| `Rendering`, `Effects` | Decoding, effects and compositing. Preview and export share them |
| `Audio`, `Playback` | Mixing, loudness, playing in sync |
| `Export`, `Recording`, `Media` | ffmpeg: destinations and encoders, capture, analysis, light copies |
| `Serialization`, `Undo` | Project files, autosave, versions |
| `Views`, `Controls`, `Timeline`, `Themes`, `Icons` | The windows. Every icon is drawn in [IconLibrary.cs](PressPlay/Icons/IconLibrary.cs) |

`PressPlayTitler` is the titler of version 0.x. It is no longer built: the title editor replaces it.

## Libraries

[ClosedXML](https://github.com/ClosedXML/ClosedXML), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet), [NAudio](https://github.com/naudio/NAudio), [OpenCvSharp](https://github.com/shimat/opencvsharp), [QuestPDF](https://www.questpdf.com/license/) (under its Community licence), [SharpVectors](https://github.com/ElinamLLC/SharpVectors) and [SkiaSharp](https://github.com/mono/SkiaSharp).
