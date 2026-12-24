# Cities: Skylines mods

For the first game, 1.21.

**[Quay Walk Fix](https://steamcommunity.com/sharedfiles/filedetails/?id=3862548086)** – people stop walking for miles along quays. No Harmony needed.

**[Track Cant](https://steamcommunity.com/sharedfiles/filedetails/?id=3862548282)** – train and monorail tracks lean into curves.

![](images/track-cant.png)

**[Tunnel View](https://steamcommunity.com/sharedfiles/filedetails/?id=3862548341)** – see the inside of tunnels when the camera follows a vehicle.

![](images/tunnel-view.png)

**[HDR Output](https://steamcommunity.com/sharedfiles/filedetails/?id=3862548405)** – real HDR on Mac displays, plus a cinema camera.

![](images/hdr-output.png)

The last three need [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=2040656402).

## Build

```
dotnet build TrackCant -c Release
```

If the game is not in the default Steam folder, add `-p:Managed=<path to Managed>`.
HDR Output also needs `HdrOutput/native/build.sh`.
Copy the dll to `Addons/Mods/<name>`, for HDR Output also `libcshdr.dylib` and `hdr.metal`.
