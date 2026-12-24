#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../.."
case "$(uname -m)" in
  x86_64) rid=linux-x64 ;;
  aarch64) rid=linux-arm64 ;;
  *) echo "Unsupported Linux architecture" >&2; exit 1 ;;
esac
project=src/tools/Kautuka.OciHook
out="$project/bin/native/$rid"
dotnet publish "$project/Kautuka.OciHook.csproj" -c Release -r "$rid" -p:PublishAot=true \
  -p:BaseIntermediateOutputPath=obj/native-hook/ -o "$out"
install -m 0755 "$out/Kautuka.OciHook" "$out/kautuka-oci-hook.new"
mv -Tf "$out/kautuka-oci-hook.new" "$out/kautuka-oci-hook"
