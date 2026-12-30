#!/usr/bin/env bash
journalctl --since  "5 minutes ago" | grep "radius"
