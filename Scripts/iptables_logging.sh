#!/usr/bin/env bash

#sudo iptables -A INPUT -p tcp  -j LOG --log-level 7 --log-prefix "IPTABLES_TCP: "
sudo iptables -D INPUT -p tcp  -j LOG --log-level 7 --log-prefix "IPTABLES_TCP: "
