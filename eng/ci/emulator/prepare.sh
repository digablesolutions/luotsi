#!/usr/bin/env bash
# Intended for a disposable GitHub-hosted Linux runner with KVM.
set -euo pipefail
sdk="${ANDROID_HOME:?}"
export PATH="$sdk/cmdline-tools/latest/bin:$sdk/platform-tools:$PATH"
echo "$sdk/platform-tools" >> "$GITHUB_PATH"
tools="$sdk/build-tools/35.0.0"
jar="$sdk/platforms/android-35/android.jar"
image='system-images;android-35;default;x86_64'
fixture=$(realpath eng/ci/emulator)
cd "${RUNNER_TEMP:?}"
sudo apt-get update -qq
sudo apt-get install -y --no-install-recommends libpulse0 libnss3 libx11-xcb1 libxcb-cursor0 libgl1 libxkbcommon-x11-0
sdkmanager 'platforms;android-35' 'build-tools;35.0.0' "$image" >/dev/null
grep -Eq '^Pkg.Revision[[:space:]]*=[[:space:]]*2$' "$sdk/system-images/android-35/default/x86_64/source.properties"
export ANDROID_AVD_HOME="$RUNNER_TEMP/avd"
mkdir -p "$ANDROID_AVD_HOME"
echo "ANDROID_AVD_HOME=$ANDROID_AVD_HOME" >> "$GITHUB_ENV"
echo no | avdmanager create avd --name proof --package "$image" --force --path "$ANDROID_AVD_HOME/proof.avd"
test -f "$ANDROID_AVD_HOME/proof.avd/config.ini"
# Keep the registration beside the disposable AVD even when the SDK tools use XDG paths.
printf 'avd.ini.encoding=UTF-8\npath=%s/proof.avd\ntarget=android-35\n' "$ANDROID_AVD_HOME" > "$ANDROID_AVD_HOME/proof.ini"
curl -fsSL --retry 3 https://dl.google.com/android/repository/emulator-linux_x64-16970787.zip -o emulator.zip
echo "a4405349d8a9c52136ab7861e5331dc40e85574bd91cb8889a298a2ff4c52e26  emulator.zip" | sha256sum -c -
unzip -q emulator.zip
sudo chown "$(id -u)" /dev/kvm
./emulator/emulator -accel-check
./emulator/emulator -version
./emulator/emulator -list-avds | grep -Fx proof

# A test-only APK, with a fresh disposable signing key and no permissions.
javac -source 8 -target 8 -bootclasspath "$jar" -d . "$fixture/ProofActivity.java"
"$tools/d8" --min-api 34 --lib "$jar" dev/luotsi/proof/ProofActivity.class
"$tools/aapt2" link -I "$jar" --manifest "$fixture/AndroidManifest.xml" -o unsigned.apk
zip -q unsigned.apk classes.dex
"$tools/zipalign" -f 4 unsigned.apk aligned.apk
keytool -genkeypair -keystore proof.jks -storepass android -keypass android -alias proof \
  -keyalg RSA -validity 2 -dname CN=Luotsi
"$tools/apksigner" sign --ks proof.jks --ks-pass pass:android --out proof.apk aligned.apk
