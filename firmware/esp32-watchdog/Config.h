#pragma once

#include <stdint.h>

// URL server laptop dan token dari PowerShell. Wi-Fi disiapkan lewat USB.
constexpr char kServerUrl[] = "http://<SERVER_IP>:8765";
constexpr char kDeviceToken[] = "<CHANGE_ME_DEVICE_TOKEN>";

// -1 memakai pin bawaan pilihan board. Untuk DevKitC-1 v1.1, isi 38
// jika board Arduino yang dipilih mengarah ke GPIO48 (revisi awal).
constexpr int kRgbPinOverride = -1;
constexpr uint8_t kRgbLevel = 48;  // Intensitas puncak per kanal, 1–255.

// Board C R8.3/R8.4. BOOT0 melalui pull-down target saat idle.
// Verifikasi kontinuitas board fisik sebelum menggunakan mode otomatis.
constexpr int kF103Boot0 = 7;   // R53 → C J12.4 → D J1.4
constexpr int kF103Reset = 6;   // R52 → C J12.3 → D J1.3
constexpr int kF401Boot0 = 16;  // R51 → U11 BOOT0
constexpr int kF401Reset = 15;  // R50 → U11 NRST
// GPIO17 dan TXD CH340 berbagi PA10. Ubah setelah TXD CH340 diisolasi.
constexpr bool kF401FlashTxIsolated = false;

// WASD melalui Galaxy A33. Biarkan false sampai TXD CH340 terisolasi dari PA10.
constexpr bool kF401DriveTxIsolated = false;
constexpr char kDriveKey[] = "";  // Isi dengan AGV_DRIVE_KEY Galaxy A33 (64 digit hex).
