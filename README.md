# HP20 Desktop app

<img src="repo/assets/hp20.png" alt="HP20 Desktop" width="240">

Desktop application for the **ALIENTEK HP20** heating plate, controlled over Bluetooth LE.
Runs on Linux and Windows, written in C# with GTK# 3.

The official application exists only for Android. HP20 Desktop speaks the same protocol — documented in
[`docs/PROTOCOL.md`](docs/PROTOCOL.md) — and is an independent, unofficial project, not affiliated with ALIENTEK.

> **Status:** tested against a simulated HP20 on Windows. It still needs validation with a real device, and on Linux.

---

## What it does

- Live temperature, target, power, timer, input voltage, fan and plate status
- Chart of temperature and power, with CSV export
- Select presets and change the current target
- Edit preset temperatures, the reflow profile and the Bluetooth name
- Store named reflow profiles locally
- Audible warning when the target is reached, or when contact is lost while heating
- Automatically reconnects to the last HP20 used

> **The application cannot turn the heater off.**
> The protocol exposes no known command for it, and closing the app leaves the plate in its current state.
> Use the physical button on the HP20, and never leave the plate heating unattended.

---

## Running

Close the Android app first — the HP20 accepts a single connection at a time.

**Linux** requires GTK 3 and BlueZ (`sudo apt install libgtk-3-0 bluez`, or your distribution's equivalent):

```sh
tar xzf hp20-desktop-linux-x64.tar.gz
./hp20-desktop/hp20-desktop
```

**Windows** 10 (2004) or later: extract the archive and run `hp20-desktop.exe`. GTK is bundled.

Add `--demo` to run against a simulated HP20, or `--demo-drop` for one that drops the connection after 12 seconds.

---

## Building

Requires the .NET 10 SDK or later and GNU Make.

```sh
make                     # build into build/
make check               # run the tests
make run ARGS=--demo     # run against a simulated HP20
sudo make install        # install into /usr/local (Linux)
```

`make help` lists the remaining targets. On Windows, run them from Git Bash or MSYS2.

The first Windows build downloads the GTK runtime into `.gtk`.

---

## AI usage

This project was **primarily developed with AI assistance**, using the official Android application as a
reference for the protocol and behaviour. AI was central to the work — not a side tool.

What this means in practice:

- The protocol implementation, GTK# UI and desktop integration were largely produced by AI, then reviewed and
  refined by hand.
- The code is therefore **not guaranteed to be free of AI-introduced defects**. Review before relying on it,
  especially around anything that touches the heater.
- Contributions are welcome from anyone — human or AI-assisted. What matters is that the result is correct,
  tested and safe.

---

## Contributing

Contributions are **very welcome** — bug reports, protocol findings, Linux testing, UI improvements, translations
and documentation are all valuable.

- Open an issue to report a bug or discuss an idea.
- Send a pull request for code or documentation changes.
- If you have a real HP20, testing on real hardware is the single most useful contribution right now.

Please keep changes focused, and include a short description of how they were tested.

---

## License

HP20 Desktop is released under the **GNU General Public License v3.0 (GPLv3)**.
See [`LICENSE`](LICENSE) for the full text.

This project is unofficial and not affiliated with ALIENTEK.
