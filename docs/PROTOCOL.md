# HP20 Bluetooth protocol

Worked out from version 1.90 of the vendor's Android app. Items marked (?) have not been checked on a real device.

## Link

Bluetooth LE. The vendor app looks for no fixed UUID: it uses the first characteristic that can read, write and
notify, or a separate write/notify pair. Writes are split into packets of 20 bytes.

## Frame

| Offset | Size | Field |
|---|---|---|
| 0 | 1 | `AF` from the host, `DF` from the device |
| 1 | 2 | Device type, little endian. `521` for the HP20, `FFFF` when asking what the device is |
| 3 | 1 | Function |
| 4 | 1 | Data length *n* |
| 5 | *n* | Data |
| 5+*n* | 1 | Checksum: all bytes of the frame add up to 0 modulo 256 |

A reply carries the same function code as its request. All numbers are unsigned and little endian unless noted.
Temperatures are in the unit currently set on the device.

## Functions

| Code | Request data | Reply data |
|---|---|---|
| `00` Identify | - | u16 device type |
| `02` Version | - | boot, app, hardware (one byte each, tenths) |
| `03` Set temperature | index, u16 temperature. Index 0-3 is a preset, 4 the current target | not checked by the vendor app |
| `04` Get presets | - | 4 × u16 |
| `05` Select preset | index 0-3 | not checked by the vendor app |
| `06` Set reflow profile | 4 × (u16 temperature, u16 seconds) | not checked by the vendor app |
| `07` Get reflow profile | - | same layout as `06` |
| `08` Set Bluetooth name | 20 bytes, ASCII, zero padded | not checked by the vendor app |
| `09` Get Bluetooth name | - | ASCII, zero terminated |
| `0A` Status | - | see below |

No function that stops heating is known.

## Status

| Offset | Type | Field |
|---|---|---|
| 0 | u16 | Plate temperature |
| 2 | u8 | Supply power, W |
| 3 | i16 | Input voltage, 0.1 V |
| 5 | u8 | Internal resistance (?) |
| 6 | u8 | Heating power, W |
| 7 | u16 | bits 0-9 target temperature, 10-11 stage or preset, 12-14 mode |
| 9 | u16 | bits 0-5 seconds, 6-11 minutes, 12 plate fault, 13 fan on, 14 Fahrenheit |

Modes: 0 home, 1 reflow, 2 constant temperature, 3 settings, 4 repair. More than 60 seconds means the timer is off.

In reflow mode the stages are preheat, soak, reflow and cooling. In repair mode the four presets are Debond, Delam,
LAM and Reballing. The fourth preset is only shown in repair mode.

## Limits

| | °C | °F | Seconds |
|---|---|---|---|
| Presets and target | 40-350 | 104-662 | |
| Preheat | 120-150 | 248-302 | 60-300 |
| Soak | 150-230 | 302-446 | 30-300 |
| Reflow | 230-300 | 446-572 | 30-300 |
| Cooling | 50-80 | 122-176 | 300-480 |

The vendor app limits the Bluetooth name to 6 characters.
