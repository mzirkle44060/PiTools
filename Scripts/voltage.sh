#!/usr/bin/env bash

#RPI4
echo '---RPI4'
for id in core sdram_c sdram_i sdram_p
do
    echo -e "$id:\t$(vcgencmd measure_volts $id)"
done
#vcgencmd measure_volts core

#RPI5
echo '---RPI5'
sudo vcgencmd pmic_read_adc

echo 'Scanning Logs 1 hour ago...'
journalctl --since  "1 hour ago" | grep "voltage"
