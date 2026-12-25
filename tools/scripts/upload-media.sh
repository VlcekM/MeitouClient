#!/usr/bin/env bash
# Uploads news videos to the site's media folder: upload-media.sh <file>... → https://meitou.martinvlcek.sk/media/<file name>
# Polaris hosts the Europa VM. Its meitou-site-data directory is mounted at /usr/share/nginx/html/media in nginx.
set -eu
[ $# -gt 0 ] || { echo "usage: upload-media.sh <file>..." >&2; exit 1; }
host=meitou.martinvlcek.sk
polaris=88.198.65.40
for file in "$@"; do
  name=$(basename -- "$file")
  [[ $name =~ ^[a-zA-Z0-9][a-zA-Z0-9._-]*$ ]] || { echo "Use a URL-safe filename: $name" >&2; exit 1; }

  # Streamed into a temporary name first, so a half-uploaded file is never served.
  ssh "root@$polaris" "incus exec europa -T -- sh -ec '
    cd /root/proj/meitou/meitou-site-data
    cat > .$name.part
    chmod 644 .$name.part
    mv -f .$name.part $name'" < "$file"
  echo "https://$host/media/$name"
done
