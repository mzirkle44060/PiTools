# Installed by dotnet-linux-utils as /etc/profile.d/dotnet-linux-utils.sh.
# Bash's built-in "help" would hide our command. "help cd" and the like still reach it through ours.
if [ -n "$BASH_VERSION" ]; then
    enable -n help
fi
