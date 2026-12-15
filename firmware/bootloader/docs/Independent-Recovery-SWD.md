# Independent Recovery SWD — read-only implementation

Status: IMPLEMENTED / OFFLINE TEST PASS / MCP RESTART REQUIRED / HARDWARE NOT QUALIFIED.
This task did not call CubeProgrammer on a physical probe, attach to STM32, reset, halt, erase, unlock, write, program option bytes or flash firmware. Current MCP process still exposes old tools; no remote restart performed.

## Files
- test/tests/agv_swd_recovery.py: fixed-command backend; no arbitrary address, command, executable path or output path supplied by remote caller.
- test/tests/agv_mcp_netbird.py: four new registered tools, separate OAuth scope recovery:read, new test_swd suite.
- test/tests/agv_mcp_netbird.pre-swd.py: exact old source backup, SHA256 a1d71bfded08dfb78fa9af9faca3cc9fcf1de3a11dc24587b7df535f010604e6.
- test/tests/test_agv_swd_recovery.py: 21 offline tests.

## Local activation
1. On laptop ensure ST-LINK and target wiring (SWDIO, SWCLK, GND, Vref), stable supply and VMOT physically disconnected, close other debugger/programmer, no active firmware update.
2. Install STM32CubeProgrammer if absent. Set AGV_MCP_CUBEPROGRAMMER_CLI to local trusted STM32_Programmer_CLI.exe absolute path if not on PATH or standard install path. Check local list command: & $env:AGV_MCP_CUBEPROGRAMMER_CLI -l st-link. This lists probes without target attachment.
3. Configure Auth0 API permission recovery:read and authorize it only for trusted MCP client/owner(s). Existing owner validation still applies. Refresh/re-authorize connector as needed to obtain new scope. No implicit privilege escalation.
4. Set AGV_MCP_SWD_SERIAL to exact ST-LINK serial from local enumeration; set AGV_MCP_SWD_ENABLE=1 only during maintenance. Default target attach disabled. Keep existing Auth0/NetBird environment unchanged.
5. Stop idle old MCP server locally (Ctrl+C) then run python .\agv_mcp_netbird.py from test/tests. Refresh tool discovery. workspace_run_tests(suite="test_swd") runs only mocked SWD tests. swd_detect lists probes; swd_f401_identity(confirm_safe=true), swd_f401_option_bytes(confirm_safe=true), swd_f401_backup(confirm_safe=true) require the above physical safety confirmations. No auto invocation on startup.

## Command policy
Allowed list: -l st-link; connection -c port=SWD mode=HOTPLUG freq=1000 sn=<locally configured probe>; -ob displ; -u <fixed address> <fixed byte count> <generated temporary file>. No -e, -w, -d, -rst, -halt, -run, -ob assignments, -rdu, under-reset mode, boot/option changes or arbitrary memory reads. HOTPLUG is intended to attach without reset/halt; verify on actual hardware and treat unexpected CLI output as failure. USB enumeration alone is not target qualification. Reject mismatched device ID, size, probe, connection mode; validate actual DBGMCU_IDCODE 0xE0042000 low12=0x433, UID at 0x1FFF7A10 length12, flash-size register 0x1FFF7A22 (read aligned four bytes from 0x1FFF7A20), OPTCR at 0x40023C14. Device ID identifies F401xD/E family, not exact package suffix. Check display RDP vs OPTCR RDP, reject non-level0 for backup, never remove protection. A Python lock serializes calls in current server process; operator must exclude other programmers/processes. CLI timeout fails, no destructive fallback.

## Backup contract
Range 0x08000000 through 0x0807FFFF inclusive, 524288 bytes each, two independent uploads. Compare device ID/revision/UID/size before, between, after reads; option bytes before/after; exact byte equality + SHA256, reject all-zero/all-FF or incorrect size. Compute whole CRC32, sectors0–7 CRC32/SHA256, protected sectors0–6 CRC32. Save to test/bin/swd-recovery/<UTC>-<uuid>/F401-current.bin, F401-readback2.bin, manifest.json. Staging and fsync each file, reread staged copies, rename unique directory on success; no overwrite; no publish on mismatch. Directory fsync/power-loss durability not guaranteed on Windows. Backup may contain sensitive firmware/config; keep local, do not commit or publish. No physical backup created in this task; tests use temp directories and synthetic image only.

## Results
Laptop MCP test_flash: 21/21 new SWD tests passed, 7 existing batch tests passed, 2 pre-existing POSIX import failures (termios unavailable on Windows), overall unittest 30 cases incl 2 failed imports. New tests cover detection/absence, local gate, confirm, serial injection, identity, option display, wrong device/mode/size, RDP nonzero, RDP disagreement, options change, exact verified backup and distinct directory, mismatch/short/UID change/uniform empty refusal, CLI failure/timeout, server source compilation/registration AST. Tests fake all hardware I/O. No live CubeProgrammer CLI parser/driver/USB/target validation yet. New test_swd will be available after restart.

## Gate
Independent recovery read-only qualification not yet complete. Actual probe/target and option bytes must be checked, current dual readback verified, and independent restore capability separately evaluated. No sector0 migration authorization. Backup before PA11 is historical and is not replaced. No changes to Stage0/1 firmware or R1 journal.
