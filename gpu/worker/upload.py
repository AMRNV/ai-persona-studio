"""Uploads to the presigned targets the engine handed out, choosing the store by the classifier result."""

from __future__ import annotations

import io
from dataclasses import dataclass
from urllib.parse import urlparse

from PIL import Image
from PIL.PngImagePlugin import PngInfo

from .classify import ImageReport
from .job import OutputTarget

# IPTC digital source type for AI-generated media (PRD §7.7). C2PA signing comes with publishing (Phase 3).
DIGITAL_SOURCE_TYPE = "http://cv.iptc.org/newscodes/digitalsourcetype/trainedAlgorithmicMedia"
XMP = (
    '<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">'
    '<rdf:Description rdf:about="" xmlns:Iptc4xmpExt="http://iptc.org/std/Iptc4xmpExt/2008-02-29/" '
    f'Iptc4xmpExt:DigitalSourceType="{DIGITAL_SOURCE_TYPE}"/></rdf:RDF></x:xmpmeta>'
)


@dataclass(frozen=True)
class Destination:
    key: str
    url: str
    nsfw_store: bool


def choose(target: OutputTarget, report: ImageReport) -> Destination:
    """SFW and certain, with an SFW target: the SFW store. Anything else: S3. When in doubt, S3."""
    if report.certain_sfw and target.sfw_key and target.sfw_upload_url:
        return Destination(target.sfw_key, target.sfw_upload_url, False)
    return Destination(target.nsfw_key, target.nsfw_upload_url, True)


def tag_ai_generated(png: bytes) -> bytes:
    """Re-saves the PNG with an XMP packet marking it AI-generated. ComfyUI's own metadata (which holds the
    prompt) is dropped: prompts stay in the engine's stores, not inside published files."""
    image = Image.open(io.BytesIO(png))
    info = PngInfo()
    info.add_itxt("XML:com.adobe.xmp", XMP)
    out = io.BytesIO()
    image.save(out, format="PNG", pnginfo=info)
    return out.getvalue()


def headers_for(url: str) -> dict[str, str]:
    headers = {"Content-Type": "image/png"}
    if ".blob.core.windows.net" in (urlparse(url).hostname or "") or "/devstoreaccount1/" in url:
        headers["x-ms-blob-type"] = "BlockBlob"  # Azure Blob SAS PUT
    return headers


def put(session, destination: Destination, body: bytes, timeout: float = 120) -> None:
    response = session.put(destination.url, data=body, headers=headers_for(destination.url), timeout=timeout)
    if response.status_code >= 300:
        raise RuntimeError(f"Upload of {destination.key} failed with HTTP {response.status_code}.")
