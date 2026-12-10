"""Long-running tool calls that outlive the AI client's request timeout.

Many MCP clients give up on a tool call after about 60 seconds, but a clash run on
a big model, a sync with central, or a confirmation dialog the user is still reading
in Revit can take longer. A tool started through JobStore.run() waits a little
(KH_JOB_WAIT seconds, default 40); if the work is not done by then it keeps running
in the background and the tool returns a job id. The AI then calls revit_job_status
to collect the result. Results are kept for an hour.
"""

from __future__ import annotations

import asyncio
import itertools
import os
import time
from dataclasses import dataclass, field
from typing import Any, Awaitable

DEFAULT_WAIT = 40.0
KEEP_SECONDS = 3600.0
MAX_STATUS_WAIT = 50.0


class JobError(RuntimeError):
    pass


@dataclass
class Job:
    id: str
    label: str
    task: asyncio.Task
    started: float = field(default_factory=time.monotonic)
    finished: float | None = None


def _default_wait() -> float:
    try:
        return max(0.0, float(os.environ.get("KH_JOB_WAIT", DEFAULT_WAIT)))
    except ValueError:
        return DEFAULT_WAIT


class JobStore:
    def __init__(self, wait: float | None = None):
        self.wait = _default_wait() if wait is None else wait
        self._jobs: dict[str, Job] = {}
        self._ids = itertools.count(1)

    def _sweep(self) -> None:
        now = time.monotonic()
        for jid in [j.id for j in self._jobs.values() if j.finished and now - j.finished > KEEP_SECONDS]:
            del self._jobs[jid]

    def _mark(self, job: Job) -> None:
        job.finished = time.monotonic()

    async def run(self, label: str, work: Awaitable[Any]) -> Any:
        """Result of `work` if it ends within the wait time, otherwise a 'running' handle.
        Exceptions from work that ends in time are raised as usual."""
        self._sweep()
        task = asyncio.ensure_future(work)
        done, _ = await asyncio.wait({task}, timeout=self.wait)
        if done:
            return task.result()
        job = Job(id=f"job-{next(self._ids)}", label=label, task=task)
        task.add_done_callback(lambda _t, j=job: self._mark(j))
        self._jobs[job.id] = job
        return self._running(job)

    def _running(self, job: Job) -> dict[str, Any]:
        return {
            "status": "running",
            "job_id": job.id,
            "command": job.label,
            "elapsed_s": round(time.monotonic() - job.started),
            "message": "Still working in Revit (a big model, or Revit is waiting for the user to confirm). "
                       "Tell the user, then call revit_job_status with this job_id to get the result.",
        }

    async def status(self, job_id: str, wait: float = 30.0) -> Any:
        """The job's result when finished (raises its error if it failed), else a 'running' handle."""
        self._sweep()
        job = self._jobs.get(job_id)
        if job is None:
            raise JobError(f"Unknown or expired job '{job_id}'. Jobs are kept for an hour after they finish.")
        if not job.task.done():
            await asyncio.wait({job.task}, timeout=max(0.0, min(wait, MAX_STATUS_WAIT)))
        if not job.task.done():
            return self._running(job)
        del self._jobs[job_id]
        return {"status": "done", "job_id": job_id, "command": job.label, "result": job.task.result()}

    def list(self) -> list[dict[str, Any]]:
        self._sweep()
        now = time.monotonic()
        return [{"job_id": j.id, "command": j.label, "done": j.task.done(),
                 "elapsed_s": round((j.finished or now) - j.started)} for j in self._jobs.values()]
