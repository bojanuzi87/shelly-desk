# GitHub publishing

After changing Shelly Desk code, verify the change, commit the intended files, and push to the configured GitHub repository on `master`. Keep unrelated local changes outside the commit.

For app changes users should receive through the updater, increment the version in `ShellyDesk.csproj` and publish both Windows packages to the corresponding GitHub Release. Tag the release `v<version>` and name the assets `ShellyDesk-<version>-win-x64.zip` and `ShellyDesk-<version>-win-x86.zip`. Make the release public only after both ZIPs have been verified.
