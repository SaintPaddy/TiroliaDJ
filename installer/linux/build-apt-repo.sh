#!/usr/bin/env bash
# Builds a signed, flat APT repository folder around one .deb, ready for GitHub Pages.
# Usage: installer/linux/build-apt-repo.sh <the .deb> <output folder>
# The signing key comes from the environment variable GPG_PRIVATE_KEY (an ASCII-armored private key without
# passphrase, stored as the repository secret APT_GPG_PRIVATE_KEY). Built by .github/workflows/release.yml.
set -euo pipefail

deb="${1:?the .deb file}"
site="${2:?output folder}"
: "${GPG_PRIVATE_KEY:?GPG_PRIVATE_KEY is empty: add the repository secret APT_GPG_PRIVATE_KEY}"

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

export GNUPGHOME
GNUPGHOME="$(mktemp -d)"
chmod 700 "$GNUPGHOME"
trap 'gpgconf --kill gpg-agent >/dev/null 2>&1 || true; rm -rf "$GNUPGHOME"' EXIT

printf '%s\n' "$GPG_PRIVATE_KEY" | gpg --batch --quiet --import
fpr="$(gpg --batch --list-secret-keys --with-colons | awk -F: '/^fpr/ {print $10; exit}')"
[ -n "$fpr" ] || { echo "No secret key found in GPG_PRIVATE_KEY" >&2; exit 1; }

mkdir -p "$site"
cp "$deb" "$site/"
cp "$here/apt-index.html" "$site/index.html"
# The public half of the key, in the binary format apt wants in /etc/apt/keyrings.
gpg --batch --export "$fpr" > "$site/tiroliadj.gpg"

cd "$site"
apt-ftparchive packages . > Packages
gzip -9 -k -f Packages
apt-ftparchive \
  -o APT::FTPArchive::Release::Origin=TiroliaDJ \
  -o APT::FTPArchive::Release::Label=TiroliaDJ \
  release . > Release
gpg --batch --yes --pinentry-mode loopback --default-key "$fpr" --clearsign -o InRelease Release
gpg --batch --yes --pinentry-mode loopback --default-key "$fpr" --armor --detach-sign -o Release.gpg Release

# Check what was just made, so a bad signature fails the build and not the user's "apt update".
gpg --batch --verify InRelease
gpg --batch --verify Release.gpg Release
echo "APT repository ready in $site (signing key $fpr)"
ls -l
