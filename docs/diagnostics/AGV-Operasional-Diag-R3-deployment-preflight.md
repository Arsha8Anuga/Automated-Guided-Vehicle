# AGV R3 — checkpoint Tahap A deployment

6 Desember 2026 WIB · **Artefak dan backup F401 PASS. Flash menunggu otorisasi operator. Acceptance sensor, kalibrasi, telemetri R3 fisik, motor, dan navigasi masih UNVERIFIED.**

## Bukti aktual

| Pemeriksaan | Hasil |
| --- | --- |
| Integritas R3 | 29/29 file manifest cocok dengan ukuran dan SHA-256 workspace, termasuk BIN, ELF, HEX dan source. Kandidat memakai build R3 terverifikasi yang sama. Rebuild atau perubahan source tidak dilakukan. |
| F401RET6 | 50.332 byte, CRC32 `C97E7401`, SHA-256 `74591f4fe3d7b71ca5345437b56d465fcb13383ed7f27cd06355446535548332`. Basis dan VTOR 0x08008000, akhir image eksklusif 0x0801449C, batas slot 0x08060000, SP 0x20018000, reset Thumb 0x080125FD. ELF dan SystemInit cocok dengan validasi R3 yang hash-nya terverifikasi. Intel HEX dibaca dari salinan A33, record/checksum dan batas divalidasi, kemudian BIN hasil rekonstruksi cocok dengan SHA, CRC dan vektor. |
| F103C6TX | 17.932 byte, CRC32 `0FCCFC3B`, SHA-256 `ac406b989268d44acb74e3ed807b8d25c18ab6e67e8850b8e269ca362cd11108`. Basis 0x08000000, akhir image eksklusif 0x0800460C, batas 0x08008000, SP 0x20002800, reset Thumb 0x080037DD. Intel HEX ke BIN diverifikasi ulang seperti F401. |
| Identitas F401 dan backup baru | Operator mengotorisasi SWD HOTPLUG baca-saja. Tool mendeteksi ST-LINK. MCU melaporkan ID 0x433, flash 512 KiB, VTref 3,19 V. Option bytes sebelum/sesudah cocok, OPTCR 0x0FFFAAED, RDP level 0. Panggilan MCP timeout sebelum respons diterima. Manifest dipublikasikan lengkap dan kedua file 524.288 byte cocok dengan SHA-256 `bf7ae107af4b1e67fe5c85079bfbdb988adad96dd001a0d961b5ea95cc196c00` / CRC32 `BBFC3A80`. Tidak ada reset yang diminta, hapus, program flash, atau penulisan option bytes. |
| Bootloader F401 aktual | Dump lengkap membuktikan penanda `RAM1 BOOT PA11`, `RAM1 ACK BEGIN` dan `RAM1 COMMITTED` di Stage0. CRC sektor 0 `2867781B`. Deskriptor Stage1 pada 0x0807FFE0 seluruhnya 0xFF. Sektor 7 berisi data lain dengan CRC `AB80CC82` dan tidak memenuhi validasi Stage1. Aplikasi saat ini valid menurut metadata Stage0 dan CRC image, ukurannya 26.328 byte. |
| Identitas F103 | Operator mengingat pembelian C6T6. Marking aktual, ID ROM dan ukuran flash perlu dikonfirmasi sebelum backup/flash F103. C6 berkapasitas 32 KiB flash dan 10 KiB SRAM. Untuk STM32 asli, ID low-density 0x412. Bila marking atau kapasitas tidak cocok, hentikan penggunaan kandidat C6 dan cocokkan target build. |
| A33 dan ESP32 | SSH A33 aktif dan agent terlihat berjalan. Gate diagnostik `enabled=false` dan `all_flash_paths_coordinated=false`. Lock V2 `65067:149727` root:root 0600. Audit root sampel tidak menemukan pemegang TTY atau USBFS atau updater aktif sebelum sesi SWD. Existing maintenance wrapper memegang lease selama SWD, lalu `RELEASE` exit 0. A33 melihat ttyACM0 VID:PID 303A:1001 dengan serial perangkat yang diharapkan. Identitas USB belum membuktikan versi flash ESP32 atau forwarding RAM1 yang sedang aktif. Gauge A33 melaporkan 22%, discharging, sekitar 3,926 V pada pembacaan sebelumnya. Konfirmasi kestabilan suplai di bawah beban sebelum sesi tulis. |
| HTTP dan versi operasional | A33 mencapai `/api/health` dengan HTTP 200. Agent aktif berbeda SHA dari checkout R3, fungsi sync menggunakan rute `/api/device/.../sync` dan header `X-AGV-Phone-Online`. Dashboard aktif yang disajikan HTTP 200 berukuran 23.096 byte, SHA `a37c883dc6c0fcc1a91f2d08bd93875feb957c870f7a05672a3bb40046b030ed`, dan tidak memiliki penanda tampilan R3 atau perhitungan freshness R3. File dashboard R3 di checkout berukuran 28.993 byte, SHA `2cbcee5b12b69376511c8e7aaf198e42086b27c11c03029f471b6bc10b379df0`. Server runtime perlu menyajikan versi R3 sebelum acceptance sensor. Status MQTT 1.4.0 saat ini hanya lulus offline. Tidak ada pengukuran telemetri sensor aktual pada tahap ini. |

Backup lengkap baru tersimpan pada `test/bin/swd-recovery/20261205T233919Z-fa87fd87b08841f7b2b7fdb7193ab82e/` dengan `manifest.json`, `F401-current.bin` dan `F401-readback2.bin`. Keduanya cocok bit-demi-bit. Sebanyak satu salinan readback identik disalin ke inbox A33 untuk verifikasi sektor, metadata dan ekstraksi kandidat rollback. Backup historis `test/bin/F401-sebelum-PA11.bin` berukuran 524.288 byte, SHA `ac0016660252ac08ddf6da5921897455a7cb7daea718a20ccdbb3e15f1900dcf`. Backup baru menjadi acuan untuk sesi R3. Keberhasilan restore penuh belum diuji.

## Artefak siap verifikasi ulang

Di A33, direktori `~/agv-inbox/r3-diagnostics-7de4ae0b0055/` berisi:

| Berkas | Ukuran | CRC32 |
| --- | ---: | --- |
| `AGV-Operasional-Diag-R3-F401.bin` | 50.332 byte | C97E7401 |
| `AGV-Operasional-Diag-R3-F103.bin` | 17.932 byte | 0FCCFC3B |
| `F401-rollback-current-0e7f0104fc51.bin` | 26.328 byte | 2C7AC835 |

SHA-256 kandidat rollback `0e7f0104fc5144ec01c309bdc6cd7dc1d5bfee9127bc5b78c86313bd9ec40617` cocok dengan payload aplikasi yang terpasang dan metadata pada backup. BIN lama 54.336 byte di inbox berasal dari versi berbeda dan tetap dipertahankan. BIN lama F103 di inbox juga berbeda dari R3 dan belum dikonfirmasi terhadap flash Board D.

## Pilihan deployment dan rollback

1. **F401 gunakan updater PA11/RAM1 konvensional yang sudah tersedia.** Source aktif pada A33 memakai `serial_device_lock()`, masuk lewat reset yang didukung bridge, menuntut respons `RAM1 BOOT PA11` sebelum `BEGIN`, dan menunggu `RAM1 COMMITTED` sebelum reset akhir. Digest updater aktif `a11dbaba0ca1f8bc4d4680a2114eecfec61745530e01c0aec196164c231afb4d`. Jalankan satu target dan satu pekerjaan pada maintenance window yang disetujui. Updater mengambil V2 sendiri. Gate diagnostik MCP tetap tertutup. Hentikan bila handshake atau verifikasi gagal, dan periksa readback lagi sebelum menentukan pemulihan. Jangan menjadwalkan erase atau retry otomatis ketika hasil transfer belum pasti. Periksa status dan readback sebelum percobaan berikutnya.
2. **H2/Stage1 tidak tersedia untuk board yang dibaca.** Jangan mencoba handoff Stage1 atau memasang Stage0/Stage1 pada sesi deployment R3. **SWD untuk baca-saja dan diagnosis recovery.** Menulis BIN R3 langsung ke 0x08008000 akan meninggalkan metadata 0x08004000 berisi ukuran/CRC aplikasi lama. Stage0 memvalidasi ukuran/CRC terhadap flash dan dapat menolak boot. Perubahan metadata atau restore SWD tidak termasuk rencana ini. Pertahankan Stage0, seluruh sektor 7, dan area recovery. Mass erase dilarang.
3. **F103 pilih UART ROM lokal yang sudah digunakan operator sebelumnya.** Verifikasi marking C6T6 dan ID/kapasitas aktual. Pada jalur pemrogram yang sudah ada, pastikan GND bersama, logika 3,3 V, TX adapter ke PA10 dan RX ke PA9, serta hanya satu sumber TX terhubung ke PA10. Pada maintenance yang disetujui, pemilihan ROM memakai BOOT0 HIGH, BOOT1 LOW, reset dan USART1 8E1. Ambil dan verifikasi backup flash penuh sesuai kapasitas yang terukur, 32 KiB mulai 0x08000000 jika perangkat C6. Hentikan bila RDP membatasi readback atau ID tidak cocok. Kandidat flash F103 adalah BIN R3 di workspace. Setelah persetujuan F103 dan verifikasi write/readback, kembalikan BOOT0 LOW dan reboot ke aplikasi. Rollback menggunakan snapshot F103 yang cocok dengan ID, pengaturan, vektor dan hash, dengan persetujuan baru.
4. **Rollback F401** memakai BIN 26.328 byte yang diekstrak dari backup di atas, melalui jalur RAM1 yang sama setelah otorisasi rollback. Jangan gunakan file historis 54.336 byte sebagai kandidat pengganti otomatis. Verifikasi commit, metadata dan CRC baca ulang. Jika handshake gagal atau perangkat tidak kembali terdeteksi, gunakan backup penuh sebagai acuan diagnosis read-only, pertahankan suplai dan isolasi VMOT, serta minta persetujuan sebelum perubahan recovery.

Sebelum mengotorisasi F401, tegaskan VMOT terputus fisik dan sekitar 0 V di terminal daya driver terhadap GND, DIP 6 OFF, suplai logika Board C stabil serta A33 memperoleh suplai yang stabil selama reset dan transfer. Tutup programmer, debugger, serial monitor dan updater lain. Validasi SHA-256 staging kembali. Tunggu hasil commit dan baca ulang metadata/aplikasi F401, lalu cek dashboard R3 sebelum melanjutkan F103. Opsi `--expect` pada updater lama khusus demo V1/V2, sedangkan acceptance R3 memerlukan CRC hasil baca ulang dan `diag_only:true` di dashboard.

## Handoff Tahap B

Muat ulang instance server HTTP uji yang sudah ada dengan dashboard R3 dari `test/dashboard.html`, port dan konfigurasi yang sama. Verifikasi respons `GET /` memiliki SHA R3 dan dashboard menampilkan **Fisik** sebagai sumber saat acceptance. Periksa PB5 dan input PWM driver rendah, firmware F401 melaporkan `diag_only:true`, serta kedua board menghasilkan frame fresh. Pengujian sensor mengikuti tabel `docs/AGV-Operasional-Diag-R3.md`. Untuk setiap stimulus rekam raw, satuan, timestamp atau interval, konfigurasi, status sensor dan status link bersama kondisi fisik. Target acceptance sensor adalah semua sensor tersedia terlihat di dashboard HTTP aktual saat motor tetap terisolasi. Integrasi MQTT produksi dicatat terpisah karena jalur diagnostik R3 memakai HTTP.

| Kelompok | Status sekarang |
| --- | --- |
| IR1–8, gyro, akselerometer, QMC, tiga ToF, INA226/INA3221, ultrasonik, HX711 | UNVERIFIED, belum ada pengukuran sensor dengan R3 terpasang. |
| Encoder dengan roda diputar manual, RFID, bumper, E-stop, charger detection, DIP dan hardware enable | UNVERIFIED, belum ada stimulus dan pengukuran fisik pada R3. |
| Kalibrasi, telemetri SCADA/MES fisik, motor/PID dan navigasi | UNVERIFIED. Motor tetap memerlukan izin keselamatan terpisah. |

Tidak ada perubahan source, layout, layanan, recovery, gate CDC, atau konfigurasi perangkat pada pekerjaan ini. Staging file dan backup baca-saja dilakukan. Referensi vendor: [ST AN2606](https://www.st.com/resource/en/application_note/an2606-introduction-to-system-memory-boot-mode-stmicroelectronics.pdf), [datasheet STM32F103x4/x6](https://www.st.com/resource/en/datasheet/cd00210843.pdf), [STM32CubeProgrammer UM2237](https://www.st.com/resource/en/user_manual/dm00403500-stm32cubeprogrammer-stmicroelectronics.pdf).

## Pemeriksaan terakhir sebelum penulisan F401

2026-12-06 06:56:03 WIB. BIN R3 F401 di A33 tetap cocok dengan SHA-256 persetujuan dan CRC32 `C97E7401`. BIN rollback cocok dengan CRC32 `2C7AC835`. File updater PA11 tetap cocok dengan digest yang diaudit. Backup SWD lengkap masih tersedia dengan hash yang sama. Probe ST-LINK terdeteksi melalui enumerasi tanpa attach. Audit A33 tidak menemukan proses updater atau pemegang descriptor TTY/USBFS yang cocok. ESP32 tetap terdeteksi di `ttyACM0` dengan identitas USB yang sama. Gate diagnostik tetap tertutup dan inode V2 tetap `65067:149727`.

A33 melaporkan 21%, `Discharging`, dan sekitar 3,925 V pada gauge. Stabilitas suplai selama transfer masih menunggu konfirmasi operator. Dashboard HTTP masih menyajikan build lama. Tahap tulis F401 belum dimulai. F103 tetap di luar lingkup sesi ini.

## Deployment F401 R3 dan verifikasi setelah penulisan

6 Desember 2026 WIB. Operator mengonfirmasi suplai A33 stabil. VMOT dipertahankan terputus. Updater PA11/RAM1 yang sudah diaudit dijalankan satu kali hanya untuk F401 melalui sesi terminal terpisah. Pengecekan SHA-256 image dan updater lulus segera sebelum penulisan. Penerimaan 50.332 byte, commit, dan reset akhir tercatat pada 07:37:15 WIB dengan `R3_FLASH_EXIT=0`. Log berada di `~/agv-inbox/r3-diagnostics-7de4ae0b0055/F401-R3-flash.PzXz4rAb`.

Readback ganda SWD selesai pukul 07:40:52 WIB dan dipublikasikan di `test/bin/swd-recovery/20261206T003829Z-d4b18b8f0cdd471caa010ebd3b1f533e/`. Panggilan MCP timeout saat alat baca masih bekerja. Pemeriksaan berkas yang dipublikasikan menemukan dua dump 524.288 byte dengan SHA-256 identik `281f90f6e27ca16821d104a6ac2a0aa89bd330ff88c13a077075e98675b271ff` dan CRC32 `B413E5C0`. Option bytes sebelum dan sesudah baca `0x0FFFAAED`, cocok dengan baseline. Lease V2 pada inode `65067:149727` dipertahankan selama pembacaan dan dilepas dengan exit 0.

- Payload aplikasi pada `0x08008000` cocok byte demi byte dengan BIN R3. Ukuran 50.332 byte, CRC32 `C97E7401`, SHA-256 `74591f4fe3d7b71ca5345437b56d465fcb13383ed7f27cd06355446535548332`, SP `0x20018000` dan reset Thumb `0x080125FD`.
- Metadata aplikasi pada `0x08004000` berisi magic `0x31475641`, ukuran 50.332 dan CRC32 `C97E7401`. Stage0 dan sektor 5–7 cocok byte demi byte dengan backup sebelum flash.
- Endpoint dashboard aktif masih menyajikan build lama dengan SHA-256 `a37c883dc6c0fcc1a91f2d08bd93875feb957c870f7a05672a3bb40046b030ed`. Flash F401 berstatus **PASS**. Telemetri fisik dan indikator runtime `diag_only:true` masih **UNVERIFIED**. F103 tidak diflash. VMOT tetap terisolasi dan gate diagnostik tetap tertutup.
