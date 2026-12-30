# TiroliaDJ

Radio automation for DJs: two decks with crossfade, Auto DJ, microphone, music library and streaming to Icecast/Shoutcast.

C# / .NET 10 / Avalonia 12, for Windows 10/11 and Linux (64-bit).

## Install

Download the latest version from the [Releases](../../releases/latest) page.



### Windows

**Installer (recommended):** download `TiroliaDJ-<version>-win-x64-setup.exe` and run it. It installs for your own user account and needs no administrator rights. Start TiroliaDJ from the Start menu.

**Zip:** download `TiroliaDJ-<version>-win-x64.zip`, unzip it anywhere and start `TiroliaDJ.App.exe`. Nothing else needs to be installed.

The program is not code signed. Windows SmartScreen may show "Windows protected your PC": click **More info**, then **Run anyway**.

**From the command line** (PowerShell):

```powershell
$release = Invoke-RestMethod https://api.github.com/repos/SaintPaddy/TiroliaDJ/releases/latest
$url = ($release.assets | Where-Object name -like '*-setup.exe').browser_download_url
Invoke-WebRequest $url -OutFile TiroliaDJ-setup.exe
Start-Process .\TiroliaDJ-setup.exe -ArgumentList '/VERYSILENT','/NORESTART' -Wait
```

Uninstall via **Settings > Apps**, or run `unins000.exe` in the install folder.



### Linux (Linux Mint, Ubuntu, Debian)

**APT repository (recommended, new versions arrive as normal updates):**

Add the repository once. After that TiroliaDJ shows up in the Software Manager, and new versions appear in the Update Manager like any other update.

```bash
sudo mkdir -p /etc/apt/keyrings
curl -fsSL https://saintpaddy.github.io/TiroliaDJ/tiroliadj.gpg | sudo tee /etc/apt/keyrings/tiroliadj.gpg > /dev/null
echo "deb [signed-by=/etc/apt/keyrings/tiroliadj.gpg] https://saintpaddy.github.io/TiroliaDJ ./" | sudo tee /etc/apt/sources.list.d/tiroliadj.list
sudo apt update
sudo apt install tiroliadj
```

This also installs `libmp3lame0`, which the stream needs. Start TiroliaDJ from the application menu, or run `tiroliadj`.

To update later: `sudo apt update && sudo apt upgrade`, or use the Update Manager.

To remove the program and the repository:

```bash
sudo apt remove tiroliadj
sudo rm /etc/apt/sources.list.d/tiroliadj.list /etc/apt/keyrings/tiroliadj.gpg
```

**Package (recommended):** download `tiroliadj_<version>_amd64.deb` and install it:

```bash
sudo apt install ./tiroliadj_*_amd64.deb

```

This also installs `libmp3lame0`, which the stream needs. Start TiroliaDJ from the application menu, or run `tiroliadj`.

**Tarball:** download `TiroliaDJ-<version>-linux-x64.tar.gz`, then:

```bash
tar -xzf TiroliaDJ-*-linux-x64.tar.gz
sudo apt install libmp3lame0
./TiroliaDJ-linux-x64/TiroliaDJ.App
```

**From the command line, without the GitHub CLI:**

```bash
curl -s https://api.github.com/repos/SaintPaddy/TiroliaDJ/releases/latest \
  | grep browser_download_url | grep '\.deb' | cut -d '"' -f 4 | xargs curl -LO
sudo apt install ./tiroliadj_*_amd64.deb
```

Uninstall with `sudo apt remove tiroliadj`.

## Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet build TiroliaDJ.sln
dotnet run --project src/TiroliaDJ.App
```

## License

[GPL-3.0](LICENSE)
