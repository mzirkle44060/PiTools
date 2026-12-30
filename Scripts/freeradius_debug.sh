#!/usr/bin/env bash
#Script used to switch the FreeRadius service on the PI into debug mode.

sudo service freeradius stop

freeradius -X
