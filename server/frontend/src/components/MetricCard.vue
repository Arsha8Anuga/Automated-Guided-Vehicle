<script setup lang="ts">
import { NCard } from 'naive-ui'
import { Motion } from 'motion-v'
defineProps<{ label: string; value: string | number; unit?: string; foot?: string; featured?: boolean; index?: number }>()
</script>
<template>
  <Motion :initial="{ opacity: 0, y: 9 }" :animate="{ opacity: 1, y: 0 }" :transition="{ duration: 0.3, delay: (index || 0) * 0.04 }" :while-hover="{ y: -2 }">
    <NCard class="metric-card" :class="{ featured }"><div class="metric-label"><span>{{ label }}</span><span class="metric-icon"><slot name="icon" /></span></div><div class="metric-value">{{ value }}<span v-if="unit" class="metric-unit">{{ unit }}</span></div><div class="metric-foot"><slot name="foot">{{ foot }}</slot></div></NCard>
  </Motion>
</template>
