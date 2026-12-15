<script setup lang="ts">
import { computed } from 'vue'
import VChart from 'vue-echarts'
import { use } from 'echarts/core'
import { LineChart, BarChart } from 'echarts/charts'
import { GridComponent, LegendComponent, TooltipComponent } from 'echarts/components'
import { CanvasRenderer } from 'echarts/renderers'
import { useReducedMotion } from 'motion-v'
import { useTheme } from '../composables/useTheme'
use([LineChart, BarChart, GridComponent, LegendComponent, TooltipComponent, CanvasRenderer])
const props = defineProps<{ labels: string[]; values: (number | null)[]; comparison?: (number | null)[]; label?: string; compareLabel?: string; unit?: string; type?: 'line' | 'bar'; height?: number }>()
const { isDark } = useTheme()
const reduceMotion = useReducedMotion()
const empty = computed(() => !props.values.some(value => typeof value === 'number'))
const option = computed(() => {
  const text = isDark.value ? '#8e9aaf' : '#69788f'
  const grid = isDark.value ? '#2a303a' : '#e7ecf4'
  const blue = isDark.value ? '#79a8ff' : '#3876e6'
  const series: any[] = [{ name: props.label || 'Aktual', type: props.type || 'line', data: props.values, smooth: 0.3, connectNulls: false, symbol: 'circle', symbolSize: 5, showSymbol: props.values.length < 3, barMaxWidth: 18, itemStyle: { color: blue, borderRadius: [4, 4, 0, 0] }, lineStyle: { width: 2.5, color: blue }, areaStyle: props.type === 'bar' ? undefined : { color: { type: 'linear', x: 0, y: 0, x2: 0, y2: 1, colorStops: [{ offset: 0, color: isDark.value ? '#4f86f740' : '#4f86f730' }, { offset: 1, color: '#4f86f700' }] } } }]
  if (props.comparison) series.push({ name: props.compareLabel || 'Teori', type: 'line', data: props.comparison, smooth: 0.25, showSymbol: false, lineStyle: { color: isDark.value ? '#667388' : '#9baabe', width: 1.5, type: 'dashed' }, itemStyle: { color: '#8997ac' } })
  return {
    animation: !reduceMotion.value, animationDuration: 400, backgroundColor: 'transparent', textStyle: { fontFamily: 'Inter Variable, sans-serif' },
    tooltip: { trigger: 'axis', backgroundColor: isDark.value ? '#242a34' : '#fff', borderColor: grid, padding: [10, 13], textStyle: { color: isDark.value ? '#edf0f7' : '#283246', fontSize: 12 }, valueFormatter: (value: number | null) => value == null ? '—' : `${Number(value).toFixed(2)} ${props.unit || ''}`, confine: true },
    grid: { top: 17, right: 16, bottom: props.comparison ? 48 : 29, left: 43 },
    legend: props.comparison ? { bottom: 0, right: 15, icon: 'roundRect', itemWidth: 12, itemHeight: 3, textStyle: { color: text, fontSize: 11 } } : undefined,
    xAxis: { type: 'category', data: props.labels, boundaryGap: props.type === 'bar', axisLine: { lineStyle: { color: grid } }, axisTick: { show: false }, axisLabel: { color: text, fontSize: 10, margin: 14, hideOverlap: true } },
    yAxis: { type: 'value', min: props.values.some(value => value != null && value < 0) ? undefined : 0, splitNumber: 4, axisLabel: { color: text, fontSize: 10 }, splitLine: { lineStyle: { color: grid, type: 'dashed', opacity: 0.7 } } }, series,
  }
})
</script>
<template><div class="empty-chart"><VChart :option="option" autoresize class="chart" :style="{ height: `${height || 218}px` }" :aria-label="label || 'Grafik data AGV'" role="img" /><div v-if="empty" class="chart-empty-label">Belum ada data {{ label?.toLowerCase() || 'terukur' }}</div></div></template>
