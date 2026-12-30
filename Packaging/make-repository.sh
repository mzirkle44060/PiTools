#!/bin/bash
# Makes an apt repository out of a folder with .deb files: adds the index, and signs it with the only key that gpg has.
# Usage: make-repository.sh <folder>. Needs apt-utils and gpg.
set -euo pipefail
cd "$1"

apt-ftparchive packages . | sed 's#^Filename: \./#Filename: #' > Packages
gzip -9kf Packages
architectures=$(sed -n 's/^Architecture: //p' Packages | sort -u | tr '\n' ' ')
# Not written into this folder at once, because it would then list itself.
release=$(apt-ftparchive -o APT::FTPArchive::Release::Origin=PiTools -o APT::FTPArchive::Release::Label=PiTools \
    -o APT::FTPArchive::Release::Suite=stable -o APT::FTPArchive::Release::Architectures="${architectures% }" \
    -o APT::FTPArchive::Release::Patterns::=Packages -o APT::FTPArchive::Release::Patterns::=Packages.gz release .)
printf '%s\n' "$release" > Release

gpg --batch --yes --digest-algo SHA512 --clearsign -o InRelease Release
gpg --batch --yes --digest-algo SHA512 --armor --detach-sign -o Release.gpg Release
# What people install, so that apt trusts this repository and nothing else trusts the key.
gpg --batch --yes --armor --export -o pitools.asc
