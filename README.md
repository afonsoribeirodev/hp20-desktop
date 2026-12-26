# HP20 Desktop

Desktop app for the ALIENTEK HP20 heating plate, over Bluetooth LE. Linux and Windows, written in C# with Avalonia.

The official app only exists for Android. This one talks to the plate with the same protocol, described in
[docs/PROTOCOL.md](docs/PROTOCOL.md). It is unofficial and not affiliated with ALIENTEK.

> **Status:** tested with a simulated HP20 on Windows. It still needs testing with a real HP20, and on Linux.

## What it does

- Finds the HP20s nearby and lists them; click one to connect
- Live temperature, target, power, timer, input voltage, fan and plate status
- Chart of temperature and power
- Select presets and change the current target
- Edit the preset temperatures, the reflow profile and the Bluetooth name
- Warning with sound when contact is lost while heating and, if turned on in the settings, when the target is reached
- Connects again by itself if the connection is lost

**It cannot turn the heater off.** The protocol has no known command for that, and closing the app leaves the plate as
it was. Use the button on the HP20, and never leave it heating unattended.

## Running

Close the phone app first: the HP20 accepts one connection at a time.

**Linux** needs BlueZ and the basic X11 libraries, which desktop systems already have
(`sudo apt install bluez libx11-6 libice6 libsm6 libfontconfig1` or your distribution's equivalent):

```sh
tar xzf hp20-desktop-linux-x64.tar.gz
./hp20-desktop/hp20-desktop
```

**Windows** 10 (2004) or later: extract the zip and run `hp20-desktop.exe`.

Add `--demo` to use a simulated HP20, or `--demo-drop` for one that loses the connection after 12 seconds.

## Building

Needs the .NET 10 SDK or later and GNU Make.

```sh
make                     # build into build/
make check               # run the tests
make run ARGS=--demo     # run it with a simulated HP20
sudo make install        # install into /usr/local (Linux)
```

On Windows, run make from Git Bash or MSYS2.

The tests also drive the real window, without needing a screen. Set `HP20_SCREENSHOTS` to a folder to get pictures of it.


## Ai Usage

This project was mainly developed by AI using the Android app as reference.
