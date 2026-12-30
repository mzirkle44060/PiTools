#!/usr/bin/env bash

sudo ip route 
sudo ip route del default
#sudo ip route add default via 10.187.102.79 dev wlan0
sudo ip route add default dev wlan0
ip route show

