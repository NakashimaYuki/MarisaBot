<template>
    <MaiCardShell v-if="data" class="session-report" bg-key="MST" :accent="accentColor" :width="960" pad-bottom="pb-8">
        <!-- 顶部眉标与同步信息 -->
        <div class="top-bar">
            <div class="eyebrow">
                <span class="eyebrow-dot" :style="{ background: accentColor }"></span>
                <span>MAIMAI DX · 出勤战报</span>
            </div>
            <div class="sync-meta">
                <span class="source-pill">{{ data.source || '水鱼' }}</span>
                <span v-if="data.syncedAtText" class="sync-time">{{ data.syncedAtText }}</span>
            </div>
        </div>

        <!-- 玩家与 Rating / ΔRating 核心总览 -->
        <header class="hero-card" :class="heroMoodClass">
            <div class="player-side">
                <img
                    v-if="data.avatarUrl && !avatarFailed"
                    :src="data.avatarUrl"
                    @error="avatarFailed = true"
                    alt=""
                    class="avatar"
                >
                <div class="player-info">
                    <div class="nickname">{{ data.nickname }}</div>
                    <div class="sub-metrics">
                        <span class="metric-chip">
                            <span class="metric-k">B35</span>
                            <strong class="metric-v">{{ data.b35Rating }}</strong>
                        </span>
                        <span class="metric-chip">
                            <span class="metric-k">B15</span>
                            <strong class="metric-v">{{ data.b15Rating }}</strong>
                        </span>
                        <span class="metric-chip">
                            <span class="metric-k">变动</span>
                            <strong class="metric-v">{{ data.changedChartCount }} 曲</strong>
                        </span>
                        <span v-if="data.prevSyncedAtText && !data.isBaseline" class="metric-muted">
                            对比 {{ data.prevSyncedAtText }}
                        </span>
                    </div>
                </div>
            </div>

            <div class="rating-side">
                <div class="plate-row">
                    <MaiDxRatingPlate :rating="data.currRating" :width="226"/>
                    <div class="delta-pill" :class="deltaClass">
                        {{ formattedDelta }}
                    </div>
                </div>
                <div class="rating-trace">
                    <template v-if="data.isBaseline">
                        <span>首次基线建档 · DX Rating {{ data.currRating }}</span>
                    </template>
                    <template v-else-if="data.deltaRating !== 0">
                        <span>{{ data.prevRating }}</span>
                        <span class="trace-arrow">→</span>
                        <strong>{{ data.currRating }}</strong>
                    </template>
                    <template v-else>
                        <span>保持 DX Rating {{ data.currRating }}</span>
                    </template>
                </div>
            </div>
        </header>

        <!-- 兜底数据源提示条（仅触发 Fallback 时显示） -->
        <div v-if="data.usedFallback && data.fallbackNotice" class="fallback-banner">
            <span class="fallback-tag">兜底同步</span>
            <span class="fallback-text">{{ data.fallbackNotice }}</span>
        </div>

        <!-- Section 1: B50 变动 / 新进榜 -->
        <section v-if="showB50Section" class="report-section">
            <div class="section-head">
                <span class="section-bar bar-b50"></span>
                <h2 class="section-title">B50 变动 / 新进榜</h2>
                <span class="section-count">{{ b50SummaryText }}</span>
                <div class="section-rule"></div>
            </div>

            <div class="b50-grid" :class="{ 'is-single': visibleB50Entries.length === 1 }">
                <article
                    v-for="entry in visibleB50Entries"
                    :key="`${entry.songId}-${entry.levelIdx}`"
                    class="b50-card mai-accent-rail"
                    :style="{ '--rail-color': diffColor(entry.levelIdx), '--rail-top': '14px', '--rail-bottom': '14px', '--rail-width': '5px' }"
                >
                    <MaiCover :song-id="entry.songId" :size="76" :frame-radius="12" :img-radius="8"/>

                    <div class="b50-body">
                        <div class="b50-meta">
                            <span
                                class="diff-pill"
                                :class="{ 'is-remaster': entry.levelIdx === 4 }"
                                :style="{ background: diffColor(entry.levelIdx) }"
                            >
                                {{ diffAbbr(entry.levelIdx) }} {{ entry.ds.toFixed(1) }}
                            </span>
                            <span class="bucket-pill" :class="entry.isNewB15 ? 'is-b15' : 'is-b35'">
                                {{ entry.isNewB15 ? 'B15' : 'B35' }}
                            </span>
                            <span v-if="entry.isNewEntry" class="new-badge">NEW</span>
                            <span class="ra-delta" :class="entry.deltaRa > 0 ? 'is-pos' : 'is-zero'">
                                {{ entry.deltaRa >= 0 ? `+${entry.deltaRa}` : entry.deltaRa }}
                            </span>
                        </div>

                        <div class="song-title">{{ entry.title }}</div>

                        <div class="ach-row">
                            <template v-if="!entry.isNewEntry && entry.prevAch != null">
                                <span class="ach-prev">{{ formatAch(entry.prevAch) }}%</span>
                                <span class="ach-arrow">→</span>
                                <strong class="ach-curr">{{ formatAch(entry.currAch) }}%</strong>
                            </template>
                            <template v-else>
                                <strong class="ach-curr is-entry">{{ formatAch(entry.currAch) }}%</strong>
                            </template>
                            <img :src="rankIconSrc(entry.currAch)" alt="" class="rank-icon">
                        </div>

                        <div class="b50-foot">
                            <span class="ra-trace">
                                <template v-if="!entry.isNewEntry && entry.prevRa != null">
                                    Ra {{ entry.prevRa }} → <b>{{ entry.currRa }}</b>
                                </template>
                                <template v-else>
                                    Ra <b>{{ entry.currRa }}</b>
                                </template>
                            </span>
                            <div class="marks">
                                <img v-if="entry.fc" :src="fcIconSrc(entry.fc)" alt="" class="mark-icon">
                                <img v-if="entry.fs" :src="fsIconSrc(entry.fs)" alt="" class="mark-icon">
                                <img v-if="entry.dxStar >= 1 && entry.dxStar <= 5" :src="dxStarSrc(entry.dxStar)" alt="" class="star-icon">
                            </div>
                        </div>
                    </div>
                </article>
            </div>

            <div v-if="extraB50Count > 0" class="more-row">
                <span class="more-pill">+{{ extraB50Count }} 首更多 B50 变动</span>
            </div>
        </section>

        <!-- Section 2: 其他亮眼突破 -->
        <section v-if="showHighlightsSection" class="report-section">
            <div class="section-head">
                <span class="section-bar bar-highlight"></span>
                <h2 class="section-title">其他亮眼突破</h2>
                <span class="section-count">{{ data.otherHighlights.length + (data.moreHighlightCount ?? 0) }} 项</span>
                <div class="section-rule"></div>
            </div>

            <div class="hl-grid" :class="{ 'is-single': visibleHighlights.length === 1 }">
                <article
                    v-for="item in visibleHighlights"
                    :key="`${item.songId}-${item.levelIdx}-${item.badge}`"
                    class="hl-row"
                >
                    <img
                        :src="coverSrcOf(item.songId)"
                        @error="onCoverError"
                        alt=""
                        class="hl-cover"
                    >
                    <div class="hl-info">
                        <div class="hl-top">
                            <span
                                class="diff-dot"
                                :style="{ background: diffColor(item.levelIdx) }"
                            ></span>
                            <span class="hl-ds">{{ diffAbbr(item.levelIdx) }} {{ item.ds.toFixed(1) }}</span>
                            <span class="hl-title">{{ item.title }}</span>
                        </div>
                        <div class="hl-bottom">
                            <span v-if="item.prevAch != null" class="hl-ach-prev">{{ formatAchShort(item.prevAch) }}% →</span>
                            <strong class="hl-ach-curr">{{ formatAch(item.currAch) }}%</strong>
                            <img v-if="item.fc" :src="fcIconSrc(item.fc)" alt="" class="hl-mark">
                            <img v-if="item.fs" :src="fsIconSrc(item.fs)" alt="" class="hl-mark">
                            <img v-if="item.dxStar && item.dxStar >= 1 && item.dxStar <= 5" :src="dxStarSrc(item.dxStar)" alt="" class="hl-star">
                        </div>
                    </div>
                    <span class="hl-badge" :class="badgeClassOf(item)">{{ item.badge }}</span>
                </article>
            </div>

            <div v-if="extraHighlightCount > 0" class="more-row">
                <span class="more-pill">+{{ extraHighlightCount }} 首更多变动</span>
            </div>
        </section>

        <!-- Section 3: 课题自动验收 CLEAR -->
        <section v-if="data.clearedKadais.length > 0" class="report-section">
            <div class="section-head">
                <span class="section-bar bar-kadai"></span>
                <h2 class="section-title">课题自动验收</h2>
                <span class="clear-header-pill">CLEAR</span>
                <div class="section-rule rule-gold"></div>
            </div>

            <div class="kadai-list">
                <article
                    v-for="(kadai, idx) in visibleClearedKadais"
                    :key="`${kadai.kadaiTitle}-${idx}`"
                    class="kadai-banner"
                >
                    <div class="kadai-head">
                        <div class="kadai-title-wrap">
                            <span class="kadai-star" aria-hidden="true">★</span>
                            <h3 class="kadai-title">{{ kadai.kadaiTitle }}</h3>
                        </div>
                        <span class="assigner-pill">
                            布置人：{{ kadai.assignerName || '自己' }}
                        </span>
                    </div>

                    <div
                        v-if="kadai.clearedSongs.length > 0"
                        class="kadai-songs"
                        :class="{ 'is-one': kadai.clearedSongs.length === 1, 'is-three': kadai.clearedSongs.length >= 3 }"
                    >
                        <div
                            v-for="song in kadai.clearedSongs.slice(0, MAX_KADAI_SONGS_PER_CARD)"
                            :key="`${song.songId}-${song.levelIdx}`"
                            class="kadai-song-chip"
                        >
                            <img :src="coverSrcOf(song.songId)" @error="onCoverError" alt="" class="kadai-cover">
                            <div class="kadai-song-info">
                                <div class="kadai-song-top">
                                    <span class="diff-dot" :style="{ background: diffColor(song.levelIdx) }"></span>
                                    <span class="kadai-song-title">{{ song.title }}</span>
                                </div>
                                <div class="kadai-song-score">
                                    <strong>{{ formatAch(song.ach) }}%</strong>
                                    <span class="kadai-clear-tag">CLEAR</span>
                                </div>
                            </div>
                        </div>
                    </div>
                </article>
            </div>

            <div v-if="extraKadaiCount > 0" class="more-row">
                <span class="more-pill">+{{ extraKadaiCount }} 项更多课题 CLEAR</span>
            </div>
        </section>

        <!-- 精简汇总态（首次建档 / 回归熔断 / 无高光变动） -->
        <section v-if="showCompactSummary" class="compact-summary" :class="compactMoodClass">
            <div class="compact-badge">{{ compactContent.badge }}</div>
            <h2 class="compact-heading">{{ compactContent.heading }}</h2>
            <p class="compact-desc">{{ compactContent.description }}</p>

            <div class="compact-stats">
                <div class="compact-stat">
                    <span class="compact-stat-label">{{ compactContent.stat1Label }}</span>
                    <strong class="compact-stat-value" :class="compactContent.stat1Tone">{{ compactContent.stat1Value }}</strong>
                </div>
                <div class="compact-stat">
                    <span class="compact-stat-label">{{ compactContent.stat2Label }}</span>
                    <strong class="compact-stat-value">{{ compactContent.stat2Value }}</strong>
                </div>
                <div class="compact-stat">
                    <span class="compact-stat-label">{{ compactContent.stat3Label }}</span>
                    <strong class="compact-stat-value">{{ compactContent.stat3Value }}</strong>
                </div>
            </div>
        </section>

        <!-- 页脚（严格保证 >= 14px） -->
        <footer class="report-footer">
            <span class="footer-brand">MARISA BOT · ATTENDANCE REPORT</span>
            <span class="footer-note">同步于 {{ data.syncedAtText || '刚刚' }}</span>
        </footer>
    </MaiCardShell>

    <div v-else-if="loaded" class="mai-card fallback-error">
        <div class="fallback-error-title">出勤战报数据加载失败</div>
    </div>
</template>

<script setup lang="ts">
import {computed, nextTick, ref} from 'vue'
import axios from 'axios'
import {useRoute} from 'vue-router'
import {context_get} from '@/GlobalVars'
import {COVER_FALLBACK, coverSrcOf, DIFF_COLORS} from '@/components/maimai/utils/song_card'
import {
    DEMO_SESSION_REPORT,
    DEMO_SESSION_REPORT_BASELINE,
    DEMO_SESSION_REPORT_CIRCUIT,
    DEMO_SESSION_REPORT_EMPTY,
    normalizeSessionReport,
    rankSlugOf,
    SessionReportData,
    SessionReportHighlight,
} from '@/components/maimai/utils/session_report_t'
import MaiCardShell from '@/components/maimai/MaiCardShell.vue'
import MaiCover from '@/components/maimai/MaiCover.vue'
import MaiDxRatingPlate from '@/components/maimai/partial/MaiDxRatingPlate.vue'

const DIFF_ABBR = ['BSC', 'ADV', 'EXP', 'MAS', 'Re:M']
const MAX_B50_SOLO = 8
const MAX_B50_WITH_OTHERS = 6
const MAX_HIGHLIGHT_DEFAULT = 6
const MAX_HIGHLIGHT_ALL_SECTIONS = 4
const MAX_KADAI_DISPLAY = 2
const MAX_KADAI_SONGS_PER_CARD = 3

const route = useRoute()
const data = ref<SessionReportData | null>(null)
const loaded = ref(false)
const avatarFailed = ref(false)

async function init() {
    try {
        if ('demo' in route.query) {
            const mode = typeof route.query.demo === 'string' ? route.query.demo.toLowerCase() : ''
            const demoPayload = mode === 'circuit'
                ? DEMO_SESSION_REPORT_CIRCUIT
                : mode === 'baseline'
                    ? DEMO_SESSION_REPORT_BASELINE
                    : mode === 'empty'
                        ? DEMO_SESSION_REPORT_EMPTY
                        : DEMO_SESSION_REPORT
            data.value = demoPayload
            await nextTick()
            await preloadAssets(demoPayload)
            return
        }

        const response = await axios.get(context_get, {
            params: {id: route.query.id, name: 'sessionReport'},
        })
        const raw = typeof response.data === 'string' ? JSON.parse(response.data) : response.data
        const normalized = normalizeSessionReport(raw)
        data.value = normalized
        await nextTick()
        await preloadAssets(normalized)
    } catch {
        data.value = null
    } finally {
        loaded.value = true
    }
}

init()

const hasOtherSectionForB50 = computed(() => {
    const d = data.value
    if (!d) return false
    return d.otherHighlights.length > 0 || d.clearedKadais.length > 0
})

const maxB50Display = computed(() => hasOtherSectionForB50.value ? MAX_B50_WITH_OTHERS : MAX_B50_SOLO)

const maxHighlightDisplay = computed(() => {
    const d = data.value
    if (!d) return MAX_HIGHLIGHT_DEFAULT
    const allThreeActive = !d.isBaseline && !d.isCircuitBroken
        && d.b50Entries.length > 0
        && d.otherHighlights.length > 0
        && d.clearedKadais.length > 0
    return allThreeActive ? MAX_HIGHLIGHT_ALL_SECTIONS : MAX_HIGHLIGHT_DEFAULT
})

const visibleB50Entries = computed(() => (data.value?.b50Entries ?? []).slice(0, maxB50Display.value))
const extraB50Count = computed(() => Math.max(0, (data.value?.b50Entries.length ?? 0) - maxB50Display.value))

const visibleHighlights = computed(() => (data.value?.otherHighlights ?? []).slice(0, maxHighlightDisplay.value))
const extraHighlightCount = computed(() => {
    const d = data.value
    if (!d) return 0
    return Math.max(0, d.moreHighlightCount ?? 0) + Math.max(0, d.otherHighlights.length - maxHighlightDisplay.value)
})

const visibleClearedKadais = computed(() => (data.value?.clearedKadais ?? []).slice(0, MAX_KADAI_DISPLAY))
const extraKadaiCount = computed(() => Math.max(0, (data.value?.clearedKadais.length ?? 0) - MAX_KADAI_DISPLAY))

const showB50Section = computed(() => {
    const d = data.value
    return Boolean(d && !d.isBaseline && !d.isCircuitBroken && visibleB50Entries.value.length > 0)
})

const showHighlightsSection = computed(() => {
    const d = data.value
    return Boolean(d && !d.isBaseline && !d.isCircuitBroken && visibleHighlights.value.length > 0)
})

const showCompactSummary = computed(() => {
    const d = data.value
    if (!d) return false
    if (d.isBaseline || d.isCircuitBroken) return true
    return !showB50Section.value && !showHighlightsSection.value && d.clearedKadais.length === 0
})

const accentColor = computed(() => {
    const d = data.value
    if (!d) return '#5ed4ff'
    if (d.isCircuitBroken) return '#f59e0b'
    if (d.clearedKadais.length > 0 && !d.isBaseline) return '#f5c451'
    if (d.deltaRating > 0) return '#34d399'
    return '#5ed4ff'
})

const heroMoodClass = computed(() => {
    const d = data.value
    if (!d) return 'mood-neutral'
    if (d.isCircuitBroken) return 'mood-amber'
    if (d.deltaRating > 0) return 'mood-gain'
    return 'mood-neutral'
})

const deltaClass = computed(() => {
    if (data.value?.isBaseline) return 'is-baseline'
    const delta = data.value?.deltaRating ?? 0
    if (delta > 0) return 'is-positive'
    if (delta < 0) return 'is-negative'
    return 'is-neutral'
})

const formattedDelta = computed(() => {
    if (data.value?.isBaseline) return '建档'
    const delta = data.value?.deltaRating ?? 0
    if (delta > 0) return `+${delta}`
    if (delta < 0) return `${delta}`
    return '±0'
})

const b50SummaryText = computed(() => {
    const entries = data.value?.b50Entries ?? []
    const newCnt = entries.filter(e => e.isNewEntry).length
    const impCnt = entries.length - newCnt
    const parts: string[] = []
    if (newCnt > 0) parts.push(`${newCnt} 首新进榜`)
    if (impCnt > 0) parts.push(`${impCnt} 首提升`)
    return parts.join(' · ') || `${entries.length} 首`
})

const compactMoodClass = computed(() => {
    const d = data.value
    if (!d) return 'is-neutral'
    if (d.isCircuitBroken) return 'is-circuit'
    if (d.isBaseline) return 'is-baseline'
    return 'is-neutral'
})

const compactContent = computed(() => {
    const d = data.value!
    if (d.isBaseline) {
        return {
            badge: 'BASELINE INITIALIZED · 首次基线建档',
            heading: '已为你建立出勤成绩基线',
            description: '已保存当前完整谱面档案与 B50 构成。下次出勤同步后，将自动展示 ΔRating、B50 新进榜与亮眼突破战报。',
            stat1Label: '当前 DX Rating',
            stat1Value: String(d.currRating),
            stat1Tone: 'tone-cyan',
            stat2Label: 'B35 / B15 构成',
            stat2Value: `${d.b35Rating} + ${d.b15Rating}`,
            stat3Label: '同步数据源',
            stat3Value: d.source || '水鱼',
        }
    }
    if (d.isCircuitBroken) {
        const deltaStr = d.deltaRating > 0 ? `+${d.deltaRating}` : `${d.deltaRating}`
        return {
            badge: 'COMEBACK SUMMARY · 回归折叠汇总',
            heading: '欢迎回归！本次大幅变动已自动折叠',
            description: d.circuitBreakReason || '距离上次同步超过 14 天或变动谱面超过 30 首，已切换为精简回归战报以避免刷屏。',
            stat1Label: 'Rating 变化',
            stat1Value: `${d.prevRating} → ${d.currRating} (${deltaStr})`,
            stat1Tone: d.deltaRating > 0 ? 'tone-emerald' : 'tone-amber',
            stat2Label: '累计变动谱面',
            stat2Value: `${d.changedChartCount} 首`,
            stat3Label: 'B35 / B15 构成',
            stat3Value: `${d.b35Rating} + ${d.b15Rating}`,
        }
    }
    return {
        badge: 'SESSION SYNCED · 出勤已同步',
        heading: '本次同步完成，B50 暂未产生新变动',
        description: d.changedChartCount > 0
            ? `本次共有 ${d.changedChartCount} 首谱面刷新个人记录，暂未进入 B50 或触发高光里程碑。`
            : '本次同步成绩与上次基线一致，继续保持手感冲击更高定数吧！',
        stat1Label: '当前 DX Rating',
        stat1Value: String(d.currRating),
        stat1Tone: 'tone-cyan',
        stat2Label: '本次变动谱面',
        stat2Value: `${d.changedChartCount} 首`,
        stat3Label: 'B35 / B15 构成',
        stat3Value: `${d.b35Rating} + ${d.b15Rating}`,
    }
})

function diffColor(levelIdx: number): string {
    return DIFF_COLORS[Math.max(0, Math.min(4, levelIdx))] ?? '#c64fe4'
}

function diffAbbr(levelIdx: number): string {
    return DIFF_ABBR[Math.max(0, Math.min(4, levelIdx))] ?? 'MAS'
}

function formatAch(ach: number): string {
    return Number.isFinite(ach) ? ach.toFixed(4) : '0.0000'
}

function formatAchShort(ach: number): string {
    return Number.isFinite(ach) ? ach.toFixed(2) : '0.00'
}

function rankIconSrc(ach: number): string {
    return `/assets/maimai/pic/rank_summary_${rankSlugOf(ach)}.png`
}

function fcIconSrc(fc: string): string {
    return `/assets/maimai/pic/icon_${fc}.png`
}

function fsIconSrc(fs: string): string {
    return `/assets/maimai/pic/icon_${fs}.png`
}

function dxStarSrc(star: number): string {
    return `/assets/maimai/pic/music_icon_dxstar_${star}.png`
}

function badgeClassOf(item: SessionReportHighlight): string {
    const kind = (item.badgeKind ?? '').toLowerCase()
    if (kind === 'app' || kind === 'ap') return 'badge-ap'
    if (kind === 'fcp' || kind === 'fc') return 'badge-fc'
    if (kind === 'sssp' || kind === 'sss') return 'badge-sss'
    if (kind === 'dx') return 'badge-dx'

    const text = item.badge.toUpperCase()
    if (text.includes('AP')) return 'badge-ap'
    if (text.includes('FC')) return 'badge-fc'
    if (text.includes('SSS')) return 'badge-sss'
    if (text.includes('DX') || text.includes('★')) return 'badge-dx'
    return 'badge-default'
}

function onCoverError(event: Event) {
    const img = event.target as HTMLImageElement
    if (!img.src.endsWith(COVER_FALLBACK)) img.src = COVER_FALLBACK
}

async function preloadAssets(payload: SessionReportData) {
    const urls = new Set<string>()
    for (const entry of payload.b50Entries.slice(0, MAX_B50_SOLO)) {
        urls.add(coverSrcOf(entry.songId))
        urls.add(rankIconSrc(entry.currAch))
        if (entry.fc) urls.add(fcIconSrc(entry.fc))
        if (entry.fs) urls.add(fsIconSrc(entry.fs))
        if (entry.dxStar >= 1 && entry.dxStar <= 5) urls.add(dxStarSrc(entry.dxStar))
    }
    for (const hl of payload.otherHighlights.slice(0, MAX_HIGHLIGHT_DEFAULT)) {
        urls.add(coverSrcOf(hl.songId))
        if (hl.fc) urls.add(fcIconSrc(hl.fc))
        if (hl.fs) urls.add(fsIconSrc(hl.fs))
        if (hl.dxStar && hl.dxStar >= 1 && hl.dxStar <= 5) urls.add(dxStarSrc(hl.dxStar))
    }
    for (const kadai of payload.clearedKadais.slice(0, MAX_KADAI_DISPLAY)) {
        for (const song of kadai.clearedSongs.slice(0, MAX_KADAI_SONGS_PER_CARD)) {
            urls.add(coverSrcOf(song.songId))
        }
    }

    await Promise.allSettled([
        document.fonts.load("700 18px 'Torus'"),
        document.fonts.load("900 18px 'SEGA NewRodin'"),
        document.fonts.load("900 28px 'Microsoft YaHei'"),
        ...Array.from(urls, src => new Promise<void>(resolve => {
            const img = new Image()
            img.onload = () => resolve()
            img.onerror = () => resolve()
            img.src = src
        })),
    ])
}
</script>

<style scoped lang="postcss" src="@/assets/css/maimai/song_card.pcss"/>

<style scoped lang="postcss">
.session-report {
    color: #fff;
}

/* 顶部眉标栏 */
.top-bar {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 16px;
}

.eyebrow {
    display: inline-flex;
    align-items: center;
    gap: 10px;
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-size: 14px;
    font-weight: 800;
    letter-spacing: 0.22em;
    color: rgba(255, 255, 255, 0.72);
}

.eyebrow-dot {
    width: 9px;
    height: 9px;
    border-radius: 9999px;
    box-shadow: 0 0 12px currentColor;
}

.sync-meta {
    display: flex;
    align-items: center;
    gap: 10px;
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-size: 14px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.72);
}

.source-pill {
    padding: 3px 12px;
    border-radius: 9999px;
    border: 1px solid rgba(255, 255, 255, 0.22);
    background: rgba(255, 255, 255, 0.08);
    color: #fff;
    font-size: 14px;
    font-weight: 800;
}

.sync-time {
    font-variant-numeric: tabular-nums;
}

/* Hero 玩家与 Rating 总览 */
.hero-card {
    margin-top: 16px;
    padding: 18px 22px;
    border-radius: 20px;
    border: 1px solid rgba(255, 255, 255, 0.14);
    background: linear-gradient(135deg, rgba(11, 14, 30, 0.72) 0%, rgba(16, 12, 34, 0.62) 100%);
    box-shadow: 0 12px 30px -14px rgba(0, 0, 0, 0.65);
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 20px;
}

.hero-card.mood-gain {
    border-color: rgba(52, 211, 153, 0.34);
    box-shadow: 0 12px 32px -12px rgba(16, 185, 129, 0.28), inset 0 0 0 1px rgba(52, 211, 153, 0.12);
}

.hero-card.mood-amber {
    border-color: rgba(245, 158, 11, 0.36);
    box-shadow: 0 12px 32px -12px rgba(245, 158, 11, 0.24);
}

.player-side {
    display: flex;
    align-items: center;
    gap: 16px;
    min-width: 0;
    flex: 1;
}

.avatar {
    width: 64px;
    height: 64px;
    border-radius: 9999px;
    object-fit: cover;
    flex-shrink: 0;
    border: 2px solid rgba(255, 255, 255, 0.35);
    box-shadow: 0 6px 16px rgba(0, 0, 0, 0.4);
}

.player-info {
    min-width: 0;
    flex: 1;
}

.nickname {
    font-family: 'Microsoft YaHei', 'SEGA NewRodin', sans-serif;
    font-size: 30px;
    font-weight: 900;
    line-height: 1.15;
    color: #fff;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
    text-shadow: 0 3px 8px rgba(0, 0, 0, 0.45);
}

.sub-metrics {
    display: flex;
    align-items: center;
    flex-wrap: wrap;
    gap: 8px 10px;
    margin-top: 10px;
}

.metric-chip {
    display: inline-flex;
    align-items: baseline;
    gap: 6px;
    padding: 3px 11px;
    border-radius: 9999px;
    background: rgba(255, 255, 255, 0.08);
    border: 1px solid rgba(255, 255, 255, 0.12);
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-size: 14px;
    font-variant-numeric: tabular-nums;
}

.metric-k {
    color: rgba(255, 255, 255, 0.62);
    font-weight: 700;
}

.metric-v {
    color: #fff;
    font-weight: 800;
}

.metric-muted {
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-size: 14px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.56);
    white-space: nowrap;
}

.rating-side {
    display: flex;
    flex-direction: column;
    align-items: flex-end;
    flex-shrink: 0;
}

.plate-row {
    display: flex;
    align-items: center;
    gap: 12px;
}

.delta-pill {
    min-width: 82px;
    padding: 7px 16px;
    border-radius: 14px;
    text-align: center;
    font-family: 'Torus', sans-serif;
    font-size: 26px;
    font-weight: 900;
    line-height: 1.1;
    font-variant-numeric: tabular-nums;
    white-space: nowrap;
}

.delta-pill.is-positive {
    color: #062116;
    background: linear-gradient(135deg, #5ef2b3 0%, #f7d154 100%);
    box-shadow: 0 0 22px rgba(94, 242, 179, 0.45), inset 0 1px 0 rgba(255, 255, 255, 0.65);
}

.delta-pill.is-neutral {
    color: rgba(255, 255, 255, 0.85);
    background: rgba(255, 255, 255, 0.1);
    border: 1px solid rgba(255, 255, 255, 0.22);
}

.delta-pill.is-baseline {
    color: #bae6fd;
    background: rgba(56, 189, 248, 0.2);
    border: 1px solid rgba(94, 212, 255, 0.45);
    font-family: 'Microsoft YaHei', sans-serif;
    font-size: 20px;
}

.delta-pill.is-negative {
    color: #ffd0d5;
    background: rgba(239, 68, 68, 0.24);
    border: 1px solid rgba(248, 113, 113, 0.45);
}

.rating-trace {
    margin-top: 8px;
    display: flex;
    align-items: baseline;
    gap: 7px;
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-size: 14px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.68);
    font-variant-numeric: tabular-nums;
}

.rating-trace strong {
    color: #fff;
    font-weight: 800;
}

.trace-arrow {
    color: rgba(255, 255, 255, 0.42);
}

/* 兜底提示条 */
.fallback-banner {
    margin-top: 14px;
    padding: 10px 16px;
    border-radius: 14px;
    border: 1px solid rgba(251, 191, 36, 0.38);
    background: rgba(245, 158, 11, 0.14);
    display: flex;
    align-items: center;
    gap: 12px;
    font-family: 'Microsoft YaHei', sans-serif;
    font-size: 14px;
    font-weight: 700;
    color: #fde68a;
}

.fallback-tag {
    flex-shrink: 0;
    padding: 2px 10px;
    border-radius: 9999px;
    background: rgba(251, 191, 36, 0.26);
    color: #fff7d6;
    font-size: 14px;
    font-weight: 900;
}

.fallback-text {
    line-height: 1.4;
}

/* 分区标题 */
.report-section {
    margin-top: 24px;
}

.section-head {
    display: flex;
    align-items: center;
    gap: 12px;
}

.section-bar {
    width: 6px;
    height: 22px;
    border-radius: 9999px;
    flex-shrink: 0;
}

.bar-b50 {
    background: linear-gradient(180deg, #5ef2b3 0%, #34d399 100%);
    box-shadow: 0 0 12px rgba(52, 211, 153, 0.55);
}

.bar-highlight {
    background: linear-gradient(180deg, #67e8f9 0%, #818cf8 100%);
    box-shadow: 0 0 12px rgba(103, 232, 249, 0.5);
}

.bar-kadai {
    background: linear-gradient(180deg, #fde047 0%, #f59e0b 100%);
    box-shadow: 0 0 12px rgba(250, 204, 21, 0.55);
}

.section-title {
    font-family: 'Microsoft YaHei', sans-serif;
    font-size: 22px;
    font-weight: 900;
    letter-spacing: 0.02em;
    white-space: nowrap;
}

.section-count {
    padding: 3px 12px;
    border-radius: 9999px;
    background: rgba(255, 255, 255, 0.09);
    border: 1px solid rgba(255, 255, 255, 0.14);
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-size: 14px;
    font-weight: 800;
    color: rgba(255, 255, 255, 0.86);
    white-space: nowrap;
}

.clear-header-pill {
    padding: 3px 14px;
    border-radius: 9999px;
    background: linear-gradient(135deg, #fde047 0%, #f59e0b 100%);
    color: #2b1604;
    font-family: 'Torus', sans-serif;
    font-size: 15px;
    font-weight: 900;
    letter-spacing: 0.1em;
}

.section-rule {
    height: 2px;
    flex: 1;
    border-radius: 9999px;
    background: linear-gradient(90deg, rgba(255, 255, 255, 0.22) 0%, rgba(255, 255, 255, 0.03) 100%);
}

.section-rule.rule-gold {
    background: linear-gradient(90deg, rgba(253, 224, 71, 0.45) 0%, rgba(253, 224, 71, 0.04) 100%);
}

/* Section 1: B50 变动卡片网格 */
.b50-grid {
    margin-top: 14px;
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 14px;
}

.b50-grid.is-single {
    grid-template-columns: 1fr;
}

.b50-card {
    display: flex;
    align-items: center;
    gap: 14px;
    padding: 13px 15px 13px 20px;
    border-radius: 18px;
    border: 1px solid rgba(255, 255, 255, 0.13);
    background: rgba(7, 9, 22, 0.64);
    box-shadow: 0 8px 22px -12px rgba(0, 0, 0, 0.55);
    min-width: 0;
}

.b50-body {
    flex: 1;
    min-width: 0;
    display: flex;
    flex-direction: column;
    gap: 6px;
}

.b50-meta {
    display: flex;
    align-items: center;
    gap: 6px;
}

.diff-pill {
    padding: 2px 9px;
    border-radius: 9999px;
    font-family: 'Torus', sans-serif;
    font-size: 14px;
    font-weight: 800;
    line-height: 1.2;
    color: #fff;
    white-space: nowrap;
}

.diff-pill.is-remaster {
    color: #461b73;
}

.bucket-pill {
    padding: 2px 8px;
    border-radius: 9999px;
    font-family: 'Torus', sans-serif;
    font-size: 14px;
    font-weight: 800;
    line-height: 1.2;
    white-space: nowrap;
}

.bucket-pill.is-b15 {
    color: #fde68a;
    background: rgba(245, 158, 11, 0.22);
    border: 1px solid rgba(251, 191, 36, 0.42);
}

.bucket-pill.is-b35 {
    color: #bae6fd;
    background: rgba(56, 189, 248, 0.18);
    border: 1px solid rgba(56, 189, 248, 0.36);
}

.new-badge {
    padding: 2px 9px;
    border-radius: 9999px;
    background: var(--new-chip-bg);
    box-shadow: var(--new-chip-shadow);
    color: #fff;
    font-family: 'Torus', sans-serif;
    font-size: 14px;
    font-weight: 900;
    line-height: 1.2;
    letter-spacing: 0.05em;
}

.ra-delta {
    margin-left: auto;
    padding: 2px 10px;
    border-radius: 9999px;
    font-family: 'Torus', sans-serif;
    font-size: 16px;
    font-weight: 900;
    line-height: 1.2;
    font-variant-numeric: tabular-nums;
    white-space: nowrap;
}

.ra-delta.is-pos {
    color: #6ee7b7;
    background: rgba(16, 185, 129, 0.22);
    border: 1px solid rgba(52, 211, 153, 0.45);
}

.ra-delta.is-zero {
    color: rgba(255, 255, 255, 0.72);
    background: rgba(255, 255, 255, 0.08);
}

.song-title {
    font-family: 'SEGA NewRodin', 'Microsoft YaHei', sans-serif;
    font-size: 18px;
    font-weight: 900;
    line-height: 1.25;
    color: #fff;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ach-row {
    display: flex;
    align-items: center;
    gap: 6px;
    font-family: 'Torus', sans-serif;
    font-variant-numeric: tabular-nums;
}

.ach-prev {
    font-size: 14px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.56);
    white-space: nowrap;
}

.ach-arrow {
    font-size: 14px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.4);
}

.ach-curr {
    font-size: 18px;
    font-weight: 800;
    color: #fff;
    white-space: nowrap;
}

.ach-curr.is-entry {
    font-size: 20px;
    color: #fef08a;
}

.rank-icon {
    margin-left: auto;
    height: 24px;
    width: auto;
    object-fit: contain;
    flex-shrink: 0;
}

.b50-foot {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 8px;
    min-height: 26px;
}

.ra-trace {
    font-family: 'Torus', sans-serif;
    font-size: 14px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.65);
    font-variant-numeric: tabular-nums;
    white-space: nowrap;
}

.ra-trace b {
    color: #fff;
    font-weight: 800;
}

.marks {
    display: flex;
    align-items: center;
    gap: 6px;
}

.mark-icon {
    height: 26px;
    width: auto;
    object-fit: contain;
}

.star-icon {
    height: 24px;
    width: auto;
    object-fit: contain;
}

/* Section 2: 其他亮眼突破紧凑行 */
.hl-grid {
    margin-top: 14px;
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 12px;
}

.hl-grid.is-single {
    grid-template-columns: 1fr;
}

.hl-row {
    display: flex;
    align-items: center;
    gap: 10px;
    padding: 10px 12px;
    border-radius: 16px;
    border: 1px solid rgba(255, 255, 255, 0.12);
    background: rgba(6, 9, 20, 0.56);
    min-width: 0;
}

.hl-cover {
    width: 48px;
    height: 48px;
    border-radius: 10px;
    object-fit: cover;
    flex-shrink: 0;
    box-shadow: 0 0 0 1px rgba(255, 255, 255, 0.28);
}

.hl-info {
    flex: 1;
    min-width: 0;
    display: flex;
    flex-direction: column;
    gap: 6px;
}

.hl-top {
    display: flex;
    align-items: center;
    gap: 6px;
    min-width: 0;
}

.diff-dot {
    width: 9px;
    height: 9px;
    border-radius: 9999px;
    flex-shrink: 0;
}

.hl-ds {
    font-family: 'Torus', sans-serif;
    font-size: 14px;
    font-weight: 800;
    color: rgba(255, 255, 255, 0.72);
    flex-shrink: 0;
}

.hl-title {
    font-family: 'SEGA NewRodin', 'Microsoft YaHei', sans-serif;
    font-size: 16px;
    font-weight: 900;
    color: #fff;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.hl-bottom {
    display: flex;
    align-items: center;
    gap: 5px;
    font-family: 'Torus', sans-serif;
    font-size: 14px;
    font-variant-numeric: tabular-nums;
    min-width: 0;
}

.hl-ach-prev {
    color: rgba(255, 255, 255, 0.55);
    font-weight: 700;
    white-space: nowrap;
}

.hl-ach-curr {
    font-size: 15px;
    font-weight: 800;
    color: #fff;
    white-space: nowrap;
}

.hl-mark {
    height: 22px;
    width: auto;
    object-fit: contain;
}

.hl-star {
    height: 20px;
    width: auto;
    object-fit: contain;
}

.hl-badge {
    flex-shrink: 0;
    padding: 5px 11px;
    border-radius: 10px;
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-size: 14px;
    font-weight: 900;
    white-space: nowrap;
    letter-spacing: 0.03em;
}

.badge-ap {
    color: #2b1200;
    background: linear-gradient(135deg, #fde047 0%, #fb923c 100%);
    box-shadow: 0 0 14px rgba(251, 146, 60, 0.4);
}

.badge-fc {
    color: #052e16;
    background: linear-gradient(135deg, #86efac 0%, #34d399 100%);
}

.badge-sss {
    color: #fef3c7;
    background: rgba(245, 158, 11, 0.25);
    border: 1px solid rgba(251, 191, 36, 0.55);
}

.badge-dx {
    color: #e0f2fe;
    background: rgba(56, 189, 248, 0.22);
    border: 1px solid rgba(56, 189, 248, 0.5);
}

.badge-default {
    color: #f3e8ff;
    background: rgba(168, 85, 247, 0.24);
    border: 1px solid rgba(192, 132, 252, 0.45);
}

.more-row {
    margin-top: 12px;
    display: flex;
    justify-content: flex-end;
}

.more-pill {
    padding: 4px 14px;
    border-radius: 9999px;
    background: rgba(255, 255, 255, 0.09);
    border: 1px solid rgba(255, 255, 255, 0.16);
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-size: 15px;
    font-weight: 800;
    color: rgba(255, 255, 255, 0.85);
}

/* Section 3: 课题自动验收 CLEAR 庆祝横幅 */
.kadai-list {
    margin-top: 14px;
    display: flex;
    flex-direction: column;
    gap: 12px;
}

.kadai-banner {
    padding: 16px 18px;
    border-radius: 18px;
    border: 1.5px solid rgba(250, 204, 21, 0.58);
    background:
        radial-gradient(460px 180px at 8% 0%, rgba(250, 204, 21, 0.2) 0%, transparent 72%),
        rgba(24, 15, 6, 0.62);
    box-shadow: 0 10px 26px -12px rgba(245, 158, 11, 0.42);
}

.kadai-head {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 14px;
}

.kadai-title-wrap {
    display: flex;
    align-items: center;
    gap: 10px;
    min-width: 0;
}

.kadai-star {
    font-size: 22px;
    color: #fde047;
    text-shadow: 0 0 14px rgba(253, 224, 71, 0.7);
    flex-shrink: 0;
}

.kadai-title {
    font-family: 'Microsoft YaHei', 'Torus', sans-serif;
    font-size: 20px;
    font-weight: 900;
    color: #fef9c3;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.assigner-pill {
    flex-shrink: 0;
    padding: 4px 14px;
    border-radius: 9999px;
    background: rgba(250, 204, 21, 0.18);
    border: 1px solid rgba(253, 224, 71, 0.45);
    font-family: 'Microsoft YaHei', sans-serif;
    font-size: 15px;
    font-weight: 800;
    color: #fde68a;
    white-space: nowrap;
}

.kadai-songs {
    margin-top: 12px;
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 10px;
}

.kadai-songs.is-one {
    grid-template-columns: 1fr;
}

.kadai-songs.is-three {
    grid-template-columns: repeat(3, minmax(0, 1fr));
}

.kadai-song-chip {
    display: flex;
    align-items: center;
    gap: 10px;
    padding: 8px 12px;
    border-radius: 12px;
    background: rgba(0, 0, 0, 0.3);
    border: 1px solid rgba(253, 224, 71, 0.24);
    min-width: 0;
}

.kadai-cover {
    width: 44px;
    height: 44px;
    border-radius: 8px;
    object-fit: cover;
    flex-shrink: 0;
}

.kadai-song-info {
    flex: 1;
    min-width: 0;
}

.kadai-song-top {
    display: flex;
    align-items: center;
    gap: 6px;
    min-width: 0;
}

.kadai-song-title {
    font-family: 'SEGA NewRodin', 'Microsoft YaHei', sans-serif;
    font-size: 15px;
    font-weight: 900;
    color: #fff;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.kadai-song-score {
    margin-top: 3px;
    display: flex;
    align-items: center;
    gap: 8px;
    font-family: 'Torus', sans-serif;
    font-size: 15px;
    font-variant-numeric: tabular-nums;
}

.kadai-song-score strong {
    color: #fde047;
    font-weight: 800;
}

.kadai-clear-tag {
    padding: 1px 8px;
    border-radius: 9999px;
    background: rgba(253, 224, 71, 0.2);
    color: #fef08a;
    font-size: 14px;
    font-weight: 900;
    letter-spacing: 0.06em;
}

/* 精简汇总态（首次建档 / 回归熔断 / 无高光变动） */
.compact-summary {
    margin-top: 22px;
    padding: 22px 24px;
    border-radius: 20px;
    border: 1px solid rgba(255, 255, 255, 0.14);
    background: rgba(8, 11, 26, 0.62);
}

.compact-summary.is-circuit {
    border-color: rgba(251, 191, 36, 0.42);
    background:
        radial-gradient(500px 220px at 10% 0%, rgba(245, 158, 11, 0.18) 0%, transparent 72%),
        rgba(14, 10, 22, 0.68);
}

.compact-summary.is-baseline {
    border-color: rgba(94, 212, 255, 0.36);
    background:
        radial-gradient(500px 220px at 10% 0%, rgba(56, 189, 248, 0.16) 0%, transparent 72%),
        rgba(8, 14, 28, 0.68);
}

.compact-badge {
    display: inline-block;
    padding: 4px 14px;
    border-radius: 9999px;
    background: rgba(255, 255, 255, 0.1);
    border: 1px solid rgba(255, 255, 255, 0.2);
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-size: 14px;
    font-weight: 800;
    letter-spacing: 0.08em;
    color: #e2e8f0;
}

.compact-summary.is-circuit .compact-badge {
    color: #fde68a;
    background: rgba(245, 158, 11, 0.2);
    border-color: rgba(251, 191, 36, 0.45);
}

.compact-summary.is-baseline .compact-badge {
    color: #bae6fd;
    background: rgba(56, 189, 248, 0.2);
    border-color: rgba(94, 212, 255, 0.45);
}

.compact-heading {
    margin-top: 14px;
    font-family: 'Microsoft YaHei', sans-serif;
    font-size: 24px;
    font-weight: 900;
    color: #fff;
}

.compact-desc {
    margin-top: 8px;
    font-family: 'Microsoft YaHei', sans-serif;
    font-size: 16px;
    font-weight: 600;
    line-height: 1.55;
    color: rgba(255, 255, 255, 0.78);
}

.compact-stats {
    margin-top: 18px;
    display: grid;
    grid-template-columns: repeat(3, minmax(0, 1fr));
    gap: 12px;
}

.compact-stat {
    padding: 14px 16px;
    border-radius: 14px;
    background: rgba(255, 255, 255, 0.06);
    border: 1px solid rgba(255, 255, 255, 0.11);
}

.compact-stat-label {
    display: block;
    font-family: 'Microsoft YaHei', sans-serif;
    font-size: 14px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.62);
}

.compact-stat-value {
    display: block;
    margin-top: 8px;
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-size: 22px;
    font-weight: 900;
    font-variant-numeric: tabular-nums;
    color: #fff;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.compact-stat-value.tone-emerald {
    color: #6ee7b7;
}

.compact-stat-value.tone-amber {
    color: #fde68a;
}

.compact-stat-value.tone-cyan {
    color: #7dd3fc;
}

/* 页脚（严格 >= 14px） */
.report-footer {
    margin-top: 24px;
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 16px;
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-size: 14px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.5);
}

.footer-brand {
    letter-spacing: 0.22em;
}

.footer-note {
    font-variant-numeric: tabular-nums;
}

/* 加载失败兜底 */
.fallback-error {
    width: 960px;
    padding: 40px 48px;
    color: #fff;
}

.fallback-error-title {
    font-family: 'Microsoft YaHei', sans-serif;
    font-size: 26px;
    font-weight: 900;
}
</style>
