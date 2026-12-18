"""The result format the .NET SageMakerImageProvider reads (it checks the same fixture)."""

import json
from pathlib import Path

from tests.test_handler import make
from tests.test_job import job

FIXTURE = json.loads((Path(__file__).parent / "fixtures" / "result.json").read_text())


def test_handler_output_has_exactly_the_fields_the_engine_reads():
    handler, *_ = make()
    result = handler.handle(job().encode())
    assert set(result) == set(FIXTURE)
    assert set(result["outputs"][0]) == set(FIXTURE["outputs"][0])
