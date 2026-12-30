#!/usr/bin/env bash

echo "###### vcgecmd get_config usb_max_current_enabled"
sudo vcgencmd get_config usb_max_current_enable
echo "###### vcgencmd get_throttled"
sudo vcgencmd get_throttled
echo "###### dmesg grep for voltage warnings"


dmesg | grep "voltage"
