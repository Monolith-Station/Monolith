# Mono
import re
import xml.etree.ElementTree as ET
from pathlib import Path


def get_engine_version() -> str:
    props = Path(__file__).resolve().parents[1] / "RobustToolbox/MSBuild/Robust.Engine.Version.props"
    version = ET.parse(props).findtext("PropertyGroup/Version")
    if not version or not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version):
        raise ValueError("Invalid RobustToolbox engine version")
    return version
