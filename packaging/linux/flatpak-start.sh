#!/bin/sh
# The Flatpak only carries the launcher and starts it on the host, outside the sandbox: it has to run Proton, the
# compilers and the games there. So it can do everything the AppImage can, and uses the same folders.
path=$(sed -n 's/^app-path=//p' /.flatpak-info)
# The command Flatpak exports for this app. It stays where it is across updates; "$path" does not.
command=${path%/app/$FLATPAK_ID/*}/exports/bin/$FLATPAK_ID
exec flatpak-spawn --host --env=AMERICASLAUNCHER_FLATPAK="$command" "$path/launcher/AmericasLauncher" "$@"
