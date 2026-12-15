<script setup lang="ts">
import { computed } from 'vue'
import { NSwitch, NTooltip } from 'naive-ui'
import { appStore, showToast, toggleAutoStationMode } from '../services/api'

const canOperate = computed(() => appStore.role === 'operator' || appStore.role === 'engineer')
const enabled = computed(() => appStore.autoStationMode)

async function handleToggle() {
  if (!canOperate.value) {
    showToast('Peran viewer hanya memiliki akses baca (Read-Only)', 'error')
    return
  }
  try {
    await toggleAutoStationMode()
  } catch (err: unknown) {
    showToast(err instanceof Error ? err.message : 'Gagal mengubah Mode Auto-Station', 'error')
  }
}
</script>

<template>
  <NTooltip><template #trigger><div class="auto-station-toggle"><NSwitch aria-label="Auto-Station tiga detik" :value="enabled" :disabled="!canOperate" :loading="appStore.autoStationLoading" size="small" @update:value="handleToggle" /><span>Auto-Station <span class="muted">· 3 detik</span></span></div></template>Konfirmasi loading, unloading, dan proses C/G otomatis setelah 3 detik.</NTooltip>
</template>
