The **GPIO pins** page shows all 40 pins as they are on the board, with what each one does now. Choose a pin to set it up, and note what is connected to it.

![The GPIO pins page](images/gpio-pins.png)

- **Choose a pin** to see what it does now, to set it up, and to note what is connected, such as *Garden pump*. The name then shows up on the board.
- **Set it again after a restart** does that by itself. Otherwise, the pin is free after a restart.
- **Watch live** shows changes as they happen. Use it to test a button or a sensor.
- Some pins can't be changed, because a bus uses them. The page says which one.

> **Careful:** the pins stand 3.3 V and give little current. A pin can light an LED through a resistor, but a relay or motor needs a driver. Two outputs against each other can damage both.

## Pins

| Command | What it does |
|---|---|
| `pins` | Show all pins |
| `sudo pins set 17 high` | Output 3.3 V. `low` outputs 0 V |
| `sudo pins set 17 in-up` | An input that is high while nothing is connected. `in-down` is low, `in` is neither |
| `sudo pins set 17 off` | Don't use it |
| `sudo pins set 17 high keep` | Also set it again after a restart |

Some programs take pins without telling Linux, so a pin that looks free may not be.

The number is the GPIO number, not the position on the board: GPIO 17 is pin 11.

## Buses
Turn them on with a switch on the page, or with `sudo pins i2c on`. Some only change after a restart, and the page tells you.

| Bus | For | Pins |
|---|---|---|
| `i2c` | Displays, sensors and clocks | GPIO 2 and 3 |
| `spi` | Fast displays, radios and converters | GPIO 7 to 11 |
| `serial` | GPS and other boards | GPIO 14 and 15 |
| `1wire` | DS18B20 thermometers | GPIO 4, with a resistor to 3.3 V |
| `pwm` | Dimming and servos | GPIO 18 and 19. Up to the Pi 4, not together with the headphone jack |

Up to the Pi 4, turning on `serial` ends a login console on those pins.

**Look for I2C devices** on the page, or `sudo pins scan`, lists what answers on I2C, and often says what it probably is. Nothing found? Check the wires, and that the device has power. Thermometers on 1-Wire show up on the page with their temperature.
