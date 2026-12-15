<script setup lang="ts">
import { computed } from 'vue'
import { VueFlow, type Node, type Edge } from '@vue-flow/core'
import { Background } from '@vue-flow/background'
import { Controls } from '@vue-flow/controls'
const props = defineProps<{ json: string }>()
interface LearnedMap { nodes: { id: string; x: number; y: number; rfid_uid: string }[]; edges: { id: string; a: string; b: string; length_cm: number }[] }
const map = computed<LearnedMap>(() => { try { return JSON.parse(props.json) } catch { return { nodes: [], edges: [] } } })
const nodes = computed<Node[]>(() => map.value.nodes.map(n => ({ id: n.id, position: { x: n.x * 2, y: -n.y * 2 }, data: { label: `${n.id} · ${n.rfid_uid}` }, draggable: false, style: { background: 'var(--panel)', color: 'var(--text)', borderColor: 'var(--blue-strong)', fontSize: '10px' } })))
const edges = computed<Edge[]>(() => map.value.edges.map(e => ({ id: e.id, source: e.a, target: e.b, type: 'straight', label: `${e.length_cm.toFixed(1)} cm`, style: { stroke: 'var(--blue-strong)', strokeWidth: 3 }, labelStyle: { fill: 'var(--text)', fontSize: '10px' }, labelBgStyle: { fill: 'var(--panel)' } })))
</script>
<template><div style="height:320px;background:var(--map-bg);border-radius:12px;margin-top:15px"><VueFlow id="discovered-map" :nodes="nodes" :edges="edges" :nodes-draggable="false" :nodes-connectable="false" :delete-key-code="null" :zoom-on-scroll="false" :min-zoom="0.1" :fit-view-options="{padding:0.3}" fit-view-on-init><Background pattern-color="var(--map-grid)" /><Controls :show-interactive="false" /></VueFlow></div></template>
