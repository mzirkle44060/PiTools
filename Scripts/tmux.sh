#!/usr/bin/env bash

WINDOW_NAME="HAL 2000"

if tmux list-windows -F '#W' | grep -q "^$WINDOW_NAME$"; then
    #echo "Window $WINDOW_NAME exists. Attaching to it."
    tmux select-window -t "$WINDOW_NAME"
else
    #echo "Window $WINDOW_NAME does not exist. Creating it."
    tmux new-window -t "$session":1 -n 'HAL 2000'

    tmux split-window -h -p 80 -t "$session":1 
    tmux split-window -v -p 75 -t "$session":1

   tmux send-keys -t "$session":1.0 'htop' Enter
   tmux send-keys -t "$session":1.1 'journalctl -f' Enter	

    #journalctl -f
    #tmux send-keys 'htop' Enter



fi


#tmux new -s "HAL 2000"
#tmux split-window -h
