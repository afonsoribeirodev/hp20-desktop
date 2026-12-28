# HP20 Desktop app

<img src="repo/assets/hp20.png" alt="HP20 Desktop" width="240">

Unoffical desktop application for the **ALIENTEK HP20** heating plate.

The official application exists only for Android. HP20 Desktop speaks the same protocol — documented in
[`docs/PROTOCOL.md`](docs/PROTOCOL.md) — and is an independent, unofficial project, not affiliated with ALIENTEK.

---

## What it does?
- Live temperature, target, power, timer, input voltage, fan and plate status
- Chart of temperature and power
- Select presets and change the current target
- Edit preset temperatures, the reflow profile and the Bluetooth name
- Automatically reconnects to the last HP20 used

## Limitations
* The protocol does not expose any way to turn off the heater so selecting the mode and stopping it has to be done through the device itself
* Firmware updates are not supported
---

## Requirements
**On Linux** .NET 10 Runtime, GTK 3, BlueZ

**On Windows** .NET 10 Runtime

---

## AI usage

This project first version was **primarily developed with AI assistance**, using the official Android application as a
reference for the protocol.

---

## Contributing

Contributions are welcome — bug reports, protocol findings, UI improvements, translations
and documentation are all valuable.
- Open an issue to report a bug or discuss an idea.
- Send a pull request for code or documentation changes.
Please keep changes focused, and include a short description of how they were tested.

---

### Special Thanks

Special thanks to [@goncermor](https://github.com/goncermor) for the idea and for testing.

---

## License

HP20 Desktop is released under the **GNU General Public License v3.0 (GPLv3)**.
See [`LICENSE`](LICENSE) for the full text.

This project is not affiliated with ALIENTEK.
