# Docker smoke tests

From the repository root, build and test the same platform. For example, on an x86-64 host with ARM64 emulation enabled, run

```bash
docker buildx build --platform linux/arm64 --load -t tuvima-smoke:arm64 .
bash tests/container/smoke.sh tuvima-smoke:arm64 linux/arm64
```

For AMD64, replace both instances of `arm64` in each command with `amd64`.

The suite starts the image with empty volumes, checks the running services and media tools, then verifies that data survives a restart. Each startup must reach Docker's `healthy` state within 180 seconds. ARM64 on an x86-64 host gets 360 seconds per startup because emulation slows both the services and their probes. This changes only how long the test waits. The image uses the same health checks on both platforms.

On timeout, check the last health status, probe output and container logs printed before cleanup. A stopped container fails immediately. The suite removes its temporary container and volumes on exit.
