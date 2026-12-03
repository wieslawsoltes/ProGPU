#!/bin/sh
set -eu
export DEBIAN_FRONTEND=noninteractive
apt-get update
mkdir /evidence/verified-debs
cd /evidence/verified-debs
apt-get download libegl-mesa0=26.2.4-1ubuntu1~26.04.1 libgbm1=26.2.4-1ubuntu1~26.04.1 libgl1-mesa-dri=26.2.4-1ubuntu1~26.04.1 libglx-mesa0=26.2.4-1ubuntu1~26.04.1 mesa-libgallium=26.2.4-1ubuntu1~26.04.1
for f in *%7e*.deb; do [ -e "$f" ] && mv "$f" "$(printf '%s' "$f" | sed 's/%7e/~/g')"; done
sha256sum -c /inputs/$RID.sha256
apt-get install -y --no-install-recommends ./*.deb python3 xvfb xauth libx11-6 libegl1 libgles2
