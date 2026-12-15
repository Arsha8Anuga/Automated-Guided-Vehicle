# Hardware, Skematik & Layout Perfboard

Folder ini menyimpan aset desain perangkat keras untuk AGV Kelompok 1.

## Struktur

- `schematics/` — Proyek skematik KiCad dan pustaka simbol/footprint kustom:
  - `AGV_MES/` — Skematik KiCad modular (`power_line`, `mcu_safety`, `aux_mcu_safety`, `motor`, `sensor`, `housekeeping`, `actuator`) beserta `ERC.rpt` dan catatan perubahan.
  - `AGV_MES_skematik/` — Skematik terstruktur 5 lembar (`1_daya` s.d. `5_housekeeping`), PDF ringkasan (`AGV_MES-skematik.pdf`), dan generator skematik Python (`generator/`).
  - `Custom Symbols/`, `SB560-3G/`, `SMBJ15A/` — Simbol dan footprint komponen khusus.
- `perfboard/` — Ekspor JSON layout perakitan papan perfboard (Board A Daya, Board B1 Rak/INA R005, Board C R8.4 F401+ESP32, Board D R2 F103, dan Strip IR R2).

## Aturan Desain Skematik KiCad

- Simbol `GND` menghadap ke bawah; simbol sumber tegangan menghadap ke atas.
- Tidak ada teks yang bertumpuk dan hindari segmen kabel yang terlalu pendek.
- Seluruh berkas auto-backup KiCad (`*-backups/`, `*.bak`) dikecualikan oleh `.gitignore`.
