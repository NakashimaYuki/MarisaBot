<template>
    <MaiCardShell
        v-if="ready"
        bg-key="MST"
        accent="#26e6ff"
        :width="1200"
        pad-bottom="pb-9"
        background="linear-gradient(168deg, #0f163c 0%, #151438 48%, #0a0b20 100%)"
    >
        <!-- Header -->
        <header class="gal-header">
            <div class="gal-title-col">
                <div class="eyebrow">MARISA BOT · B50 THEME GALLERY</div>
                <h1 class="page-title">{{ headerTitle }}</h1>
            </div>

            <div class="current-box" :class="{'is-random': !activeThemeId}">
                <span class="current-label">当前背景</span>
                <span class="current-val">{{ activeThemeDisplay }}</span>
            </div>
        </header>

        <!-- Command usage strip -->
        <div class="cmd-bar">
            <span class="cmd-item">
                <span class="cmd-code">mai 背景 &lt;主题名/ID&gt;</span>
                <span>切换专属背景</span>
            </span>
            <span class="cmd-dot">·</span>
            <span class="cmd-item">
                <span class="cmd-code">mai 背景 随机</span>
                <span>恢复随机轮换</span>
            </span>
            <span class="cmd-count">共 {{ allThemes.length }} 款</span>
        </div>

        <!-- Hero Row: Featured DX 2027 CiRCLE + Random Default -->
        <section class="hero-row">
            <!-- CiRCLE Featured Card -->
            <div class="hero-card hero-circle" :class="{active: activeThemeId === 'circle'}">
                <div class="hero-swatch theme-circle">
                    <div class="swatch-stage hero-stage">
                        <div class="mai-deco-bg stage-fill"></div>
                    </div>
                    <div class="mini-cards-row">
                        <span class="mini-card"></span>
                        <span class="mini-card"></span>
                        <span class="mini-card"></span>
                    </div>
                    <span class="badge-new">NEW 2027</span>
                    <span v-if="activeThemeId === 'circle'" class="badge-active">当前使用</span>
                </div>
                <div class="hero-info">
                    <div class="hero-name-line">
                        <span class="hero-name">CiRCLE</span>
                        <span class="hero-id">circle</span>
                    </div>
                    <div class="hero-desc">舞萌 DX 2027 粉彩圆环舞台</div>
                    <div class="hero-alias">别名：圆环 / 2027</div>
                </div>
            </div>

            <!-- Random Default Card -->
            <div class="hero-card hero-random" :class="{active: !activeThemeId}">
                <div class="hero-swatch random-swatch">
                    <div class="random-mosaic">
                        <span class="rm-tile theme-circle"><span class="mai-deco-bg stage-fill"></span></span>
                        <span class="rm-tile theme-rainbow"><span class="mai-deco-bg stage-fill"></span></span>
                        <span class="rm-tile theme-aurora"><span class="mai-deco-bg stage-fill"></span></span>
                        <span class="rm-tile theme-sakura"><span class="mai-deco-bg stage-fill"></span></span>
                        <span class="rm-tile theme-vapor"><span class="mai-deco-bg stage-fill"></span></span>
                        <span class="rm-tile theme-ocean"><span class="mai-deco-bg stage-fill"></span></span>
                    </div>
                    <div class="mini-cards-row">
                        <span class="mini-card"></span>
                        <span class="mini-card"></span>
                        <span class="mini-card"></span>
                    </div>
                    <span class="badge-default">默认模式</span>
                    <span v-if="!activeThemeId" class="badge-active">当前使用</span>
                </div>
                <div class="hero-info">
                    <div class="hero-name-line">
                        <span class="hero-name">随机主题</span>
                        <span class="hero-id">random</span>
                    </div>
                    <div class="hero-desc">随机轮换全部 {{ allThemes.length }} 款主题</div>
                    <div class="hero-alias">指令：mai 背景 随机</div>
                </div>
            </div>
        </section>

        <!-- Section Heading for 25 Classic Polished Themes -->
        <div class="sec-head">
            <span class="sec-title">经典主题一览</span>
            <span class="sec-sub">{{ classicThemes.length }} 款精选 · 全面高对比度优化</span>
            <div class="sec-line"></div>
        </div>

        <!-- Perfect 5 x 5 Grid of 25 Classic Themes -->
        <section class="theme-grid">
            <div
                v-for="t in classicThemes"
                :key="t.id"
                class="theme-card"
                :class="{active: activeThemeId === t.id}"
            >
                <div class="grid-swatch" :class="`theme-${t.id}`">
                    <div class="swatch-stage grid-stage">
                        <div v-if="t.id === 'collage'" class="bg-collage stage-fill">
                            <img v-for="(cid, idx) in sampleCovers" :key="`${cid}-${idx}`" :src="`/assets/maimai/cover/${cid}.png`" alt="" @error="onCoverError">
                        </div>
                        <div class="mai-deco-bg stage-fill"></div>
                    </div>
                    <div class="mini-cards-row compact">
                        <span class="mini-card"></span>
                        <span class="mini-card"></span>
                    </div>
                    <span v-if="activeThemeId === t.id" class="badge-active compact">当前使用</span>
                </div>
                <div class="card-meta">
                    <div class="card-name">{{ t.name }}</div>
                    <div class="card-id">{{ t.id }}</div>
                </div>
            </div>
        </section>

        <!-- Footer -->
        <footer class="gal-footer">
            <span class="foot-hint">提示：所有 B50 系列成绩卡均会应用当前背景设置</span>
            <span class="foot-brand">MARISA BOT · B50 THEMES</span>
        </footer>
    </MaiCardShell>
</template>

<script setup lang="ts">
import {computed, ref} from 'vue'
import axios from 'axios'
import {useRoute} from 'vue-router'
import {context_get} from '@/GlobalVars'
import MaiCardShell from '@/components/maimai/MaiCardShell.vue'
import {
    B50_THEMES,
    B50ThemeGalleryPayload,
    B50ThemeInfo,
    normalizeB50Theme,
} from '@/components/maimai/utils/best_t'

const DEFAULT_COVERS = [
    11400, 11401, 11402, 11404, 11405, 11407,
    11408, 11410, 11411, 11412, 11413, 11415,
    11418, 11419, 11420, 11421, 11422, 11423,
]

const route = useRoute()
const ready = ref(false)
const payload = ref<B50ThemeGalleryPayload>({})

const allThemes = computed<readonly B50ThemeInfo[]>(() => B50_THEMES)
const classicThemes = computed(() => allThemes.value.filter(t => t.id !== 'circle'))

const activeThemeId = computed<string | null>(() => {
    const queryTheme = typeof route.query.theme === 'string' ? route.query.theme : null
    if (queryTheme) {
        return queryTheme.trim().toLowerCase() === 'random' ? null : normalizeB50Theme(queryTheme)
    }

    const demoParam = typeof route.query.demo === 'string' ? route.query.demo.trim().toLowerCase() : ''
    if (demoParam) {
        if (demoParam === 'random') return null
        return normalizeB50Theme(demoParam) ?? 'circle'
    }

    const raw = payload.value.current_theme ?? payload.value.currentTheme ?? null
    return normalizeB50Theme(raw)
})

const activeThemeDisplay = computed(() => {
    if (!activeThemeId.value) return '随机 (全部轮换)'
    const found = allThemes.value.find(t => t.id === activeThemeId.value)
    return found ? `${found.name} (${found.id})` : activeThemeId.value
})

const headerTitle = computed(() => {
    const nick = payload.value.nickname?.trim()
    return nick ? `${nick} 的 B50 背景主题` : 'B50 背景主题一览'
})

const sampleCovers = computed(() => {
    const src = payload.value.sample_covers?.length ? payload.value.sample_covers : DEFAULT_COVERS
    const out: number[] = []
    for (let i = 0; i < 18; i++) {
        out.push(src[i % src.length])
    }
    return out
})

function onCoverError(e: Event) {
    const img = e.target as HTMLImageElement | null
    if (!img || img.dataset.fallbackApplied) return
    img.dataset.fallbackApplied = '1'
    img.src = '/assets/maimai/cover/0.png'
}

function normalizePayload(raw: unknown): B50ThemeGalleryPayload {
    const obj = (typeof raw === 'string' ? JSON.parse(raw) : raw) as Record<string, unknown> | null
    if (!obj || typeof obj !== 'object') return {}
    return {
        nickname: (obj.nickname ?? obj.Nickname) as string | undefined,
        current_theme: (obj.current_theme ?? obj.currentTheme ?? obj.CurrentTheme) as string | null | undefined,
        sample_covers: (obj.sample_covers ?? obj.sampleCovers ?? obj.SampleCovers) as number[] | undefined,
    }
}

const hasDemo = route.query.demo !== undefined

if (hasDemo) {
    payload.value = {
        nickname: 'Marisa ★',
        current_theme: typeof route.query.demo === 'string' && route.query.demo.toLowerCase() === 'random' ? null : 'circle',
        sample_covers: DEFAULT_COVERS,
    }
    ready.value = true
} else {
    axios.get(context_get, {params: {id: route.query.id, name: 'b50Themes'}})
        .then(res => {
            payload.value = normalizePayload(res.data)
        })
        .catch(() => {
            payload.value = {}
        })
        .finally(() => {
            ready.value = true
        })
}
</script>

<style scoped lang="postcss" src="@/assets/css/maimai/song_card.pcss"/>
<style scoped lang="postcss" src="@/assets/css/maimai/b50_themes.pcss"/>

<style scoped>
.gal-header {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 24px;
}

.gal-title-col {
    min-width: 0;
}

.eyebrow {
    font-family: 'Torus', sans-serif;
    font-weight: 700;
    font-size: 16px;
    letter-spacing: 0.28em;
    color: rgba(164, 236, 255, 0.85);
}

.page-title {
    margin: 8px 0 0;
    font-family: 'Resource Han Rounded', 'Microsoft YaHei', sans-serif;
    font-weight: 900;
    font-size: 38px;
    line-height: 1.15;
    color: #ffffff;
    text-shadow: 0 4px 16px rgba(0, 0, 0, 0.4);
}

.current-box {
    flex-shrink: 0;
    display: flex;
    flex-direction: column;
    align-items: flex-end;
    gap: 4px;
    padding: 12px 22px;
    border-radius: 18px;
    background: rgba(38, 230, 255, 0.14);
    border: 2px solid rgba(38, 230, 255, 0.72);
    box-shadow: 0 0 22px rgba(38, 230, 255, 0.22);
}

.current-box.is-random {
    background: rgba(255, 110, 199, 0.14);
    border-color: rgba(255, 110, 199, 0.72);
    box-shadow: 0 0 22px rgba(255, 110, 199, 0.2);
}

.current-label {
    font-family: 'Microsoft YaHei', sans-serif;
    font-weight: 700;
    font-size: 16px;
    color: rgba(255, 255, 255, 0.78);
}

.current-val {
    font-family: 'Microsoft YaHei', 'Torus', sans-serif;
    font-weight: 900;
    font-size: 22px;
    line-height: 1.15;
    color: #ffffff;
}

/* Command bar */
.cmd-bar {
    margin-top: 20px;
    padding: 13px 20px;
    border-radius: 16px;
    background: rgba(255, 255, 255, 0.08);
    border: 1px solid rgba(255, 255, 255, 0.16);
    display: flex;
    align-items: center;
    gap: 14px;
    font-family: 'Microsoft YaHei', 'Torus', sans-serif;
    font-weight: 700;
    font-size: 18px;
    color: rgba(255, 255, 255, 0.9);
}

.cmd-item {
    display: inline-flex;
    align-items: center;
    gap: 10px;
}

.cmd-code {
    padding: 4px 12px;
    border-radius: 10px;
    background: rgba(12, 18, 48, 0.78);
    border: 1px solid rgba(38, 230, 255, 0.45);
    color: #8bf4ff;
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-weight: 700;
    font-size: 17px;
}

.cmd-dot {
    opacity: 0.45;
}

.cmd-count {
    margin-left: auto;
    padding: 4px 14px;
    border-radius: 9999px;
    background: rgba(255, 212, 71, 0.18);
    border: 1px solid rgba(255, 212, 71, 0.55);
    color: #ffe37a;
    font-size: 17px;
    font-weight: 800;
}

/* Hero row (CiRCLE + Random) */
.hero-row {
    margin-top: 22px;
    display: grid;
    grid-template-columns: repeat(2, 1fr);
    gap: 18px;
}

.hero-card {
    display: flex;
    align-items: stretch;
    gap: 18px;
    padding: 14px;
    border-radius: 22px;
    background: rgba(255, 255, 255, 0.07);
    border: 2px solid rgba(255, 255, 255, 0.14);
}

.hero-card.hero-circle {
    background: linear-gradient(135deg, rgba(255, 95, 181, 0.2), rgba(255, 179, 226, 0.12));
    border-color: rgba(255, 128, 210, 0.58);
}

.hero-card.active {
    border-color: #ff6cc2;
    box-shadow: 0 0 0 2px rgba(255, 108, 194, 0.45), 0 10px 28px rgba(249, 62, 172, 0.28);
}

.hero-swatch {
    position: relative;
    width: 252px;
    height: 126px;
    flex-shrink: 0;
    border-radius: 14px;
    overflow: hidden;
    box-shadow: inset 0 0 0 1.5px rgba(255, 255, 255, 0.28);
}

.swatch-stage {
    position: absolute;
    left: 0;
    top: 0;
    transform-origin: top left;
    pointer-events: none;
}

.hero-stage {
    width: 1260px;
    height: 630px;
    transform: scale(0.2);
}

.grid-stage {
    width: 1000px;
    height: 460px;
    transform: scale(0.2);
}

.stage-fill {
    position: absolute;
    inset: 0;
}

.random-mosaic {
    position: absolute;
    inset: 0;
    display: grid;
    grid-template-columns: repeat(3, 1fr);
    grid-template-rows: repeat(2, 1fr);
}

.rm-tile {
    position: relative;
    overflow: hidden;
}

.mini-cards-row {
    position: absolute;
    left: 10px;
    right: 10px;
    bottom: 10px;
    display: grid;
    grid-template-columns: repeat(3, 1fr);
    gap: 6px;
    z-index: 2;
}

.mini-cards-row.compact {
    left: 8px;
    right: 8px;
    bottom: 8px;
    grid-template-columns: repeat(2, 1fr);
    gap: 5px;
}

.mini-card {
    height: 18px;
    border-radius: 5px;
    background: rgba(255, 255, 255, 0.92);
    box-shadow: 0 3px 8px rgba(0, 0, 0, 0.26);
}

.mini-cards-row.compact .mini-card {
    height: 14px;
    border-radius: 4px;
}

.badge-new,
.badge-default,
.badge-active {
    position: absolute;
    z-index: 3;
    padding: 3px 10px;
    border-radius: 9999px;
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-weight: 800;
    font-size: 16px;
    line-height: 1.2;
}

.badge-new {
    left: 8px;
    top: 8px;
    background: linear-gradient(135deg, #e02090, #ff5fb5);
    color: #ffffff;
    box-shadow: 0 0 0 2px rgba(255, 255, 255, 0.95), 0 4px 12px rgba(154, 24, 102, 0.45);
}

.badge-default {
    left: 8px;
    top: 8px;
    background: rgba(16, 18, 42, 0.85);
    border: 1px solid rgba(255, 255, 255, 0.35);
    color: #ffffff;
}

.badge-active {
    right: 8px;
    top: 8px;
    background: #26e6ff;
    color: #09122e;
    box-shadow: 0 4px 12px rgba(0, 0, 0, 0.4);
}

.badge-active.compact {
    left: 8px;
    right: auto;
    top: 8px;
    padding: 2px 9px;
    font-size: 16px;
}

.hero-info {
    flex: 1;
    min-width: 0;
    display: flex;
    flex-direction: column;
    justify-content: center;
    gap: 8px;
}

.hero-name-line {
    display: flex;
    align-items: baseline;
    gap: 10px;
}

.hero-name {
    font-family: 'Resource Han Rounded', 'Microsoft YaHei', sans-serif;
    font-weight: 900;
    font-size: 28px;
    line-height: 1.1;
    color: #ffffff;
}

.hero-id {
    font-family: 'Torus', sans-serif;
    font-weight: 700;
    font-size: 18px;
    color: #8bf4ff;
}

.hero-desc {
    font-family: 'Microsoft YaHei', sans-serif;
    font-weight: 700;
    font-size: 18px;
    line-height: 1.3;
    color: rgba(255, 255, 255, 0.9);
}

.hero-alias {
    font-family: 'Microsoft YaHei', 'Torus', sans-serif;
    font-weight: 600;
    font-size: 16px;
    color: rgba(255, 255, 255, 0.72);
}

/* Section heading */
.sec-head {
    margin-top: 26px;
    margin-bottom: 16px;
    display: flex;
    align-items: center;
    gap: 14px;
}

.sec-title {
    font-family: 'Resource Han Rounded', 'Microsoft YaHei', sans-serif;
    font-weight: 900;
    font-size: 24px;
    color: #ffffff;
}

.sec-sub {
    font-family: 'Microsoft YaHei', 'Torus', sans-serif;
    font-weight: 700;
    font-size: 16px;
    color: rgba(255, 255, 255, 0.68);
}

.sec-line {
    flex: 1;
    height: 2px;
    border-radius: 9999px;
    background: linear-gradient(90deg, rgba(38, 230, 255, 0.55), rgba(255, 255, 255, 0.08));
}

/* 5 x 5 Classic Theme Grid */
.theme-grid {
    display: grid;
    grid-template-columns: repeat(5, 1fr);
    gap: 14px;
}

.theme-card {
    border-radius: 16px;
    padding: 9px;
    background: rgba(255, 255, 255, 0.07);
    border: 2px solid rgba(255, 255, 255, 0.12);
    display: flex;
    flex-direction: column;
    gap: 9px;
}

.theme-card.active {
    background: rgba(38, 230, 255, 0.14);
    border-color: #26e6ff;
    box-shadow: 0 0 0 2px rgba(38, 230, 255, 0.35), 0 8px 20px rgba(38, 230, 255, 0.22);
}

.grid-swatch {
    position: relative;
    width: 100%;
    height: 88px;
    border-radius: 10px;
    overflow: hidden;
    box-shadow: inset 0 0 0 1px rgba(255, 255, 255, 0.25);
}

.card-meta {
    display: flex;
    align-items: baseline;
    justify-content: space-between;
    gap: 6px;
    padding: 0 2px 2px;
}

.card-name {
    font-family: 'Microsoft YaHei', 'Resource Han Rounded', sans-serif;
    font-weight: 900;
    font-size: 20px;
    line-height: 1.15;
    color: #ffffff;
    white-space: nowrap;
}

.card-id {
    font-family: 'Torus', sans-serif;
    font-weight: 700;
    font-size: 16px;
    line-height: 1.15;
    color: rgba(164, 236, 255, 0.85);
    white-space: nowrap;
}

/* Footer */
.gal-footer {
    margin-top: 24px;
    padding-top: 16px;
    border-top: 1px solid rgba(255, 255, 255, 0.14);
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 16px;
}

.foot-hint {
    font-family: 'Microsoft YaHei', 'Torus', sans-serif;
    font-weight: 700;
    font-size: 16px;
    color: rgba(255, 255, 255, 0.72);
}

.foot-brand {
    font-family: 'Torus', sans-serif;
    font-weight: 700;
    font-size: 16px;
    letter-spacing: 0.24em;
    color: rgba(255, 255, 255, 0.62);
}
</style>
