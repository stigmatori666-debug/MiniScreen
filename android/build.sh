#!/bin/sh
# Сборка APK без Android Studio (Ubuntu): apt install aapt apksigner zipalign dalvik-exchange android-sdk-platform-23 openjdk-17-jdk
# Запуск: android/build.sh <файл-ключа> <пароль> <готовый.apk>
# Ключ подписи в репозиторий не кладётся. Обновление ставится поверх, только если подписано тем же ключом.
set -e
key=$(realpath "$1"); pass=$2; out=$(realpath -m "$3")
cd "$(dirname "$0")"
jar=/usr/lib/android-sdk/platforms/android-23/android.jar
tmp=$(mktemp -d); trap 'rm -rf "$tmp"' EXIT
[ -f "$key" ] || keytool -genkeypair -keystore "$key" -storepass "$pass" -keypass "$pass" -alias remote -keyalg RSA -keysize 2048 -validity 10000 -dname "CN=MiniScreen"
javac -nowarn --release 8 -classpath "$jar" -d "$tmp/classes" java/app/miniscreen/remote/*.java
dalvik-exchange --dex --min-sdk-version=26 --output="$tmp/classes.dex" "$tmp/classes"
aapt package -f -M AndroidManifest.xml -S res -A assets -I "$jar" \
  --min-sdk-version 26 --target-sdk-version 35 --version-code 1 --version-name 1.0 -F "$tmp/raw.apk"
(cd "$tmp" && zip -q raw.apk classes.dex)
zipalign -f 4 "$tmp/raw.apk" "$tmp/aligned.apk"
apksigner sign --ks "$key" --ks-pass "pass:$pass" --out "$out" "$tmp/aligned.apk"
apksigner verify "$out"
rm -f "$out.idsig"
