# Android client port

This directory is the Android application entry point for the LyoCrystal client.

## Target

- Android package: APK
- Runtime architecture: `android-arm64`
- Rendering/game logic: `Client_MonoGame.Shared`
- Entry point: `MainActivity` (`AndroidGameActivity`)

## Build

The repository workflow `.github/workflows/phase1-android-client-build.yml` restores and publishes this project as an APK.

## Acceptance

A successful APK build is only a packaging milestone. Device acceptance still requires launching the app, validating resource-root selection and real map/character rendering, then testing continuous touch movement and protocol synchronization against the simulator.

The Windows simulator artifact is a separate test dependency and is not the Android client deliverable.
