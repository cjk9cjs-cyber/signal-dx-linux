# Signal DX on Linux

Linux port of the two Windows programs.

## Decoder

`decoder/` is Signal DX Digi Decoder. The DSP, FT8/FT4/WSPR, CAT, and logging code is the existing core. The Windows UI is WPF, so the window here is a new Avalonia shell.

The window lists capture devices, draws the 200–3000 Hz waterfall, and decodes each finished FT8 or FT4 period with `jtdxjt9`. It also looks for `ft8code` and `rigctld`.

```bash
dotnet run --project decoder/src/SignalDx.App/SignalDx.App.csproj
```

The Mint package includes JTDX Contest `jtdxjt9`, WSJT-X `ft8code` / `ft4code` / `wsprd`, and Hamlib `rigctld`. It is built for Linux Mint 22 or newer.

Download the tester build from the Releases page: <https://github.com/cjk9cjs-cyber/signal-dx-linux/releases>

Unzip `SignalDx-mint-x64.zip`, then:

```bash
chmod +x run-on-mint.sh
./run-on-mint.sh
```

Leave Monitor on through one full FT8 or FT4 period.

## Logger

`logger/` is Signal DX Logger, the Electron logbook. The UI already runs on Linux. This tree adds a Linux package build and looks for Trusted QSL as `tqsl` on `PATH` or in `/usr/bin`.

```bash
cd logger
npm install
npm run dev
```

`npm run dist:linux` builds an AppImage and a `.deb`. LoTW upload still needs Trusted QSL installed on the machine.
