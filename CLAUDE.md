# CLAUDE.md

This file provides guidance to Claude Code when working in this repository.

## Shared Context

Read `PROJECT_CONTEXT.md` first for the product, architecture, scene layout, packages, external services, and planned features.

## Claude-Specific Workflow

- Claude Code can modify scenes and scripts through Unity MCP (`com.coplaydev.unity-mcp`)
- After any script change, always check `read_console` for compile errors before continuing
- Editor-side testing happens on PC even though the build target is Android / Meta Quest
- XR Interaction Simulator is present, so VR interactions can be tested without a headset
- For audio streaming tests, start the STT server first so `VoiceInputManager` can connect successfully
