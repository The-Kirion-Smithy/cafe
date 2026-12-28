#!/usr/bin/env python3
"""Convert one docker save image to an OCI image layout archive without rebuilding."""
import hashlib
import gzip
import io
import json
import sys
import tarfile
from pathlib import Path

source, destination = map(Path, sys.argv[1:3])
with tarfile.open(source) as docker_tar:
    entries = json.load(docker_tar.extractfile("manifest.json"))
    if len(entries) != 1:
        raise SystemExit("Expected exactly one saved image")
    entry = entries[0]
    blobs = {}

    def add(payload):
        digest = hashlib.sha256(payload).hexdigest()
        blobs[digest] = payload
        return digest

    config = docker_tar.extractfile(entry["Config"]).read()
    diff_ids = json.loads(config)["rootfs"]["diff_ids"]
    config_hash = add(config)
    layers = []
    if len(diff_ids) != len(entry["Layers"]):
        raise SystemExit("Layer count does not match config diff IDs")
    for name, diff_id in zip(entry["Layers"], diff_ids):
        payload = docker_tar.extractfile(name).read()
        digest = add(payload)
        compressed = payload.startswith(b"\x1f\x8b")
        uncompressed = gzip.decompress(payload) if compressed else payload
        if "sha256:" + hashlib.sha256(uncompressed).hexdigest() != diff_id:
            raise SystemExit("Layer does not match config diff ID: " + name)
        layers.append({"mediaType": "application/vnd.oci.image.layer.v1.tar+gzip" if compressed else "application/vnd.oci.image.layer.v1.tar", "digest": "sha256:" + digest, "size": len(payload)})
    manifest = json.dumps({"schemaVersion": 2, "mediaType": "application/vnd.oci.image.manifest.v1+json", "config": {"mediaType": "application/vnd.oci.image.config.v1+json", "digest": "sha256:" + config_hash, "size": len(config)}, "layers": layers}, separators=(",", ":")).encode()
    manifest_hash = add(manifest)
    ref_name = destination.name.removesuffix(".oci.tar")
    index = json.dumps({"schemaVersion": 2, "manifests": [{"mediaType": "application/vnd.oci.image.manifest.v1+json", "digest": "sha256:" + manifest_hash, "size": len(manifest), "annotations": {"org.opencontainers.image.ref.name": ref_name}}]}, separators=(",", ":")).encode()
    with tarfile.open(destination, "w") as oci_tar:
        for name, payload in [("oci-layout", b'{"imageLayoutVersion":"1.0.0"}'), ("index.json", index)] + [("blobs/sha256/" + digest, payload) for digest, payload in blobs.items()]:
            info = tarfile.TarInfo(name)
            info.size = len(payload)
            info.mtime = 0
            info.mode = 0o644
            oci_tar.addfile(info, io.BytesIO(payload))
print("OCI_MANIFEST_DIGEST=sha256:" + manifest_hash)
print("OCI_CONFIG_DIGEST=sha256:" + config_hash)
