<template>
    <main v-if="data" ref="canvas" class="group-rank" :class="[`theme-${theme}`, {dark: darkTheme, 'by-dx': byDx}]"
          :data-ready="ready" :style="{'--level': levelColor}">
        <div v-if="theme === 'collage'" class="bg-collage" aria-hidden="true">
            <img v-for="n in 72" :key="n" :src="coverSrcOf(data.songId)" alt="" @error="fallback($event, COVER_FALLBACK)">
        </div>
        <div class="mai-deco-bg" aria-hidden="true"></div>

        <header class="hero glass">
            <img class="cover" :src="coverSrcOf(data.songId)" alt="" @error="fallback($event, COVER_FALLBACK)">
            <div class="song">
                <div class="title-line">
                    <h1 :class="fontClass(data.title)">{{ data.title }}</h1>
                    <span class="type" :class="{deluxe: data.chartType === 'DX'}">{{ data.chartType }}</span>
                </div>
                <div class="tags">
                    <span class="difficulty" :class="{remaster: !isUtage && data.levelIndex === 4}">{{ data.levelLabel }} {{ data.ds.toFixed(1) }}</span>
                    <span class="scope">{{ scope }}</span>
                    <span v-if="byDx" class="dx-sort">DX分排行</span>
                </div>
            </div>
            <img class="version" :src="data.versionLogo || defaultLogo" :alt="data.versionName" @error="fallback($event, defaultLogo)">
        </header>

        <section class="standings" aria-label="群内排名">
            <template v-for="(entry, i) in rows" :key="i">
                <div v-if="i === data.entries.length" class="divider"><h2>你的排名</h2></div>
                <article class="place" :class="{mine: entry.isSelf}">
                    <div class="medal" :class="{'long-rank': entry.rank > 99}" :data-rank="entry.rank">{{ entry.rank }}</div>
                    <div class="record glass">
                        <div class="portrait" :style="{background: avatarColor(entry.nickname)}">
                            {{ Array.from(entry.nickname)[0] }}
                            <img v-if="entry.avatarUrl" :src="entry.avatarUrl" alt="" @error="entry.avatarUrl = ''">
                        </div>
                        <div class="identity">
                            <div class="name-line">
                                <strong :class="fontClass(entry.nickname)">{{ entry.nickname }}</strong>
                                <span v-if="entry.isSelf" class="self-label">我</span>
                            </div>
                            <div v-if="entry.rating > 0" class="rating">
                                <i :style="{background: ratingColor(entry.rating)}"></i>DX Rating <b>{{ entry.rating }}</b>
                            </div>
                        </div>
                        <div class="scores">
                            <div class="achievement">
                                <span v-for="(digit, j) in entry.achievement.toFixed(4)" :key="j"
                                      :class="{digit: digit !== '.'}">{{ digit }}</span><small>%</small>
                            </div>
                            <div class="dx-score">
                                <span class="star">
                                    <img v-if="entry.dxStar" :src="pic('music_icon_dxstar_' + entry.dxStar)" alt="" @error="fallback($event)">
                                </span>
                                <b><span v-for="(digit, j) in String(entry.dxScore)" :key="j" class="digit">{{ digit }}</span></b>
                                <span class="maximum">/ {{ entry.maxDxScore }}</span>
                            </div>
                        </div>
                        <div class="badges">
                            <span v-for="slot in slots" :key="slot">
                                <img v-if="entry[slot]" :src="pic('icon_' + entry[slot])" :alt="entry[slot]" @error="fallback($event)">
                            </span>
                        </div>
                        <img class="grade" :src="pic('rank_' + entry.rate)" :alt="entry.rate" @error="fallback($event)">
                    </div>
                </article>
            </template>
            <div v-if="!rows.length" class="glass empty">暂无游玩成绩</div>
        </section>

        <section class="stats glass">
            <h2>成绩分布 · 本群</h2>
            <dl class="metrics">
                <div v-for="[label, value] in metrics" :key="label">
                    <dt>{{ label }}</dt>
                    <dd>{{ value }}</dd>
                </div>
            </dl>
            <div class="average">
                <h3>平均达成率</h3>
                <b>{{ data.stats.avgAchievement.toFixed(4) }}%</b>
            </div>
            <div class="track"><div :style="{width: Math.min(100, data.stats.avgAchievement / 101 * 100) + '%'}"></div></div>
            <div v-for="chart in charts" :key="chart.title" class="distribution">
                <h3>
                    <svg viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round" stroke-linecap="round" aria-hidden="true">
                        <path :d="chart.icon"/>
                    </svg>
                    {{ chart.title }}
                </h3>
                <div class="stack" aria-hidden="true">
                    <div v-for="part in chart.parts" :key="part.label" :style="{width: part.percent + '%', background: part.color}">
                        {{ part.caption }}
                    </div>
                </div>
                <ul class="legend">
                    <li v-for="part in chart.parts" :key="part.label">
                        <i :style="{background: part.color}"></i>{{ part.label }} <b>{{ part.value }}</b>
                        <span>{{ part.percent.toFixed(1) }}%</span>
                    </li>
                </ul>
            </div>
        </section>

        <footer>
            <div>
                <template v-if="data.pageCount > 1">共 {{ data.pageCount }} 页 · 回 <b>p{{ data.page < data.pageCount ? data.page + 1 : 1 }}</b> 翻页　·　</template>
                <template v-if="data.requesterJoined">发「mai 退出群榜」可退出</template>
                <em v-else>发「mai 加入群榜」即可上榜</em>
            </div>
            <div>本群共 {{ data.totalMembers }} 人入榜　·　<span>GENERATED BY MARISABOT</span></div>
        </footer>
    </main>
    <div v-else-if="failed" class="group-rank empty">群榜数据加载失败</div>
</template>

<script setup lang="ts">
import {computed, nextTick, ref, watch} from 'vue'
import {useRoute} from 'vue-router'
import axios from 'axios'
import {context_get} from '@/GlobalVars'
import {B50_THEMES, normalizeB50Theme} from './utils/best_t'
import {coverSrcOf, COVER_FALLBACK, isUtageId, UTAGE} from './utils/song_card'
import {formatPct, groupRankDemo, normalizeGroupRank, type GroupRankPayload} from './utils/group_rank_t'

const route = useRoute()
const data = ref<GroupRankPayload | null>(null)
const canvas = ref<HTMLElement>()
const ready = ref(false)
const failed = ref(false)
const defaultLogo = '/assets/maimai/version/maimaidx.png'
const slots = ['fc', 'fs'] as const
const levelColors = ['#22b53b', '#f59e0b', '#ef4444', '#9b4ce0', '#a855f7']
const isUtage = computed(() => Boolean(data.value && (isUtageId(data.value.songId) || data.value.levelLabel === '宴')))
const levelColor = computed(() => {
    if (!data.value) return levelColors[3]
    return isUtage.value ? UTAGE.main : (levelColors[data.value.levelIndex] ?? levelColors[3])
})
const theme = computed(() => normalizeB50Theme(typeof route.query.theme === 'string' ? route.query.theme : null)
    ?? normalizeB50Theme(data.value?.theme) ?? 'circle')
const darkTheme = computed(() => B50_THEMES.find(item => item.id === theme.value)?.dark)
const byDx = computed(() => data.value?.sortMode === 'dx')
const rows = computed(() => {
    const d = data.value
    if (!d) return []
    return d.selfEntry ? [...d.entries, d.selfEntry] : d.entries
})
const scope = computed(() => {
    const d = data.value
    if (!d) return ''
    const offset = (d.page - 1) * d.pageSize
    return offset && d.entries.length ? `群内 #${offset + 1}–${offset + d.entries.length}` : `群内 Top ${Math.min(d.pageSize, d.totalRanked)}`
})

function fontClass(value: string) {
    return /[\u4e00-\u9fff]/.test(value) && !/[\u3040-\u30ff]/.test(value) ? 'han' : 'rodin'
}

function avatarColor(name: string) {
    let hash = 0
    for (const char of name) hash = (Math.imul(hash, 31) + char.charCodeAt(0)) >>> 0
    const hue = hash % 360
    return `linear-gradient(140deg, hsl(${hue} 86% 76%), hsl(${hue + 42} 65% 49%))`
}

function ratingColor(rating: number) {
    if (rating >= 15000) return 'linear-gradient(135deg, #ff6797 10%, #ffc449 34%, #38daca 57%, #8884ff 80%)'
    if (rating >= 14500) return 'linear-gradient(135deg, #8bc9ea, #bb8fe3)'
    if (rating >= 14000) return '#eeb044'
    if (rating >= 13000) return '#84a8cb'
    return '#acbaca'
}

const metrics = computed(() => {
    if (!data.value) return []
    const s = data.value.stats
    const f = s.fcDist
    const ap = f.ap + f.app
    return [
        ['游玩人数', s.playedCount],
        ['AP 率', formatPct(s.apRate, ap, s.playedCount) + '%'],
        ['FC 率', formatPct(s.fcRate, ap + f.fc + f.fcp, s.playedCount) + '%'],
        ['平均 DX 分', Math.round(s.avgDxScore)],
        ['标准差', s.stdDev.toFixed(2)],
    ]
})

const charts = computed(() => {
    if (!data.value) return []
    const {rankDist: r, fcDist: f, playedCount} = data.value.stats
    function part(label: string, color: string, value: number, caption = label) {
        const percent = playedCount ? value * 100 / playedCount : 0
        return {label, color, value, percent, caption: percent >= (label === 'Not FC' ? 14 : 10) ? caption : ''}
    }
    return [
        {
            title: '评级分布', icon: 'M3 17V9h3v8zM9 17V3h3v14zM15 17V6h3v11z',
            parts: [
                part('SSS+', '#f43f5e', r.sssp, String(r.sssp)), part('SSS', '#ec4899', r.sss, String(r.sss)),
                part('SS+', '#a855f7', r.ssp, String(r.ssp)), part('SS', '#6366f1', r.ss, String(r.ss)),
                part('Other', '#94a3b8', r.other, String(r.other)),
            ],
        },
        {
            title: 'FC 分布', icon: 'M17.8 9a8 8 0 1 1-4.1-6M6 9l4 4 8-9',
            parts: [
                part('Not FC', '#94a3b8', f.none), part('FC', '#34d399', f.fc), part('FC+', '#22c55e', f.fcp),
                part('AP', '#eab308', f.ap), part('AP+', '#f59e0b', f.app),
            ],
        },
    ]
})

function pic(name: string) {
    return `/assets/maimai/pic/${name}.png`
}

function fallback(event: Event, replacement?: string) {
    const img = event.target as HTMLImageElement
    if (replacement && img.getAttribute('src') !== replacement) img.src = replacement
    else img.style.visibility = 'hidden'
}

async function preloadAssets(root: HTMLElement) {
    // CSS 背景不在 DOM 图片列表中，截图就绪前需同时等待上下两层彩带解码。
    const backgrounds = theme.value === 'circle'
        ? ['/assets/maimai/b50/circle_top.svg', '/assets/maimai/b50/circle_bottom.svg']
        : []
    const images = Array.from(root.querySelectorAll('img'))
    const original = images.map(img => img.src)
    await Promise.all([
        ...backgrounds.map(src => {
            const img = new Image()
            img.src = src
            return img.decode()
        }),
        Promise.allSettled([
            ...images.map(img => img.decode()),
            document.fonts.load("700 32px 'Torus'"), document.fonts.load("900 18px 'SEGA NewRodin'"),
            document.fonts.load("900 16px 'Resource Han Rounded'"),
        ]),
    ])
    await new Promise(requestAnimationFrame)
    await Promise.allSettled(images.filter((img, i) => img.src !== original[i]).map(img => img.decode()))
    await document.fonts.ready
}

watch(() => [route.query.id, route.query.demo], async (_, __, onCleanup) => {
    let active = true
    onCleanup(() => { active = false })
    ready.value = failed.value = false
    data.value = null
    try {
        const result = 'demo' in route.query
            ? groupRankDemo(String(route.query.demo || '1').toLowerCase())
            : normalizeGroupRank((await axios.get(context_get, {params: {id: route.query.id, name: 'groupRank'}})).data)
        if (!active) return
        data.value = result
        await nextTick()
        if (active && canvas.value) await preloadAssets(canvas.value)
        if (active) ready.value = true
    } catch {
        if (active) failed.value = true
    }
}, {immediate: true})
</script>

<style scoped lang="postcss" src="@/assets/css/maimai/b50_themes.pcss"/>
<style scoped lang="postcss">
.group-rank {
    position: relative;
    isolation: isolate;
    width: 960px;
    min-width: 960px;
    max-width: 960px;
    overflow: hidden;
    box-sizing: border-box;
    padding: 26px 28px 24px;
    color: #162238;
    font: 700 16px/1.3 'Torus', 'Resource Han Rounded', 'Microsoft YaHei', sans-serif;
    font-variant-numeric: tabular-nums;
    --glass: linear-gradient(110deg, #ffffffdc, #f6fcffbf 45%, #ffffffa6);
    --shadow: 0 5px 13px #18589417, inset 0 1px 2px #ffffffab;
}
.group-rank.dark, .theme-collage, .theme-gold, .theme-honey, .theme-bauhaus {
    --glass: linear-gradient(105deg, #fffffff5, #f6fbffdf 50%, #ffffffcc);
}
.group-rank.theme-circle {
    --ink: #2b2147;
    --glass: linear-gradient(110deg, #ffffffed, #fff9fdd1 46%, #f7f3ffb8);
    --shadow: inset 0 1px 3px #fff, 0 3px 8px #be368313, 0 9px 18px -10px #65196745;
    color: var(--ink);
}
.mai-deco-bg, .bg-collage { position: absolute; inset: 0; z-index: -1; overflow: hidden; }
.glass {
    background: var(--glass);
    border: 1.5px solid rgba(255,255,255,.88);
    border-radius: 22px;
    box-shadow: var(--shadow);
    backdrop-filter: blur(16px) saturate(1.15);
}
.empty { padding: 32px; text-align: center; }
.hero {
    display: grid;
    grid-template-columns: 104px minmax(0, 1fr) 148px;
    align-items: center;
    gap: 22px;
    padding: 17px 24px 17px 19px;
    margin-bottom: 16px;
    overflow: hidden;
}
.hero::before {
    content: '';
    position: absolute;
    inset: 0;
    z-index: -1;
    background:
        radial-gradient(circle at calc(100% - 98px) 50%, #fff6 76px, #fff9 77px 79px, transparent 80px 89px, #fff8 90px 91px, transparent 92px),
        linear-gradient(115deg, transparent 62%, #ffffff4d 62% 64%, transparent 64% 66%, #fff4 66% 72%, transparent 72%);
}
.cover {
    width: 104px;
    height: 104px;
    border-radius: 16px;
    object-fit: cover;
    box-shadow: 0 0 0 2px white, 0 0 0 4px var(--level), 0 6px 16px color-mix(in srgb, var(--level) 44%, transparent);
}
.version { width: 148px; height: 80px; object-fit: contain; filter: drop-shadow(0 4px 6px #233b6238); }
.title-line, .tags, .name-line, .rating { display: flex; align-items: center; white-space: nowrap; }
.title-line { gap: 14px; }
.rodin { font-family: 'SEGA NewRodin', 'Microsoft YaHei', sans-serif; }
.han { font-family: 'Microsoft YaHei', 'Resource Han Rounded', sans-serif; }
h1, .name-line strong { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; line-height: 1.45; }
h1 { font-size: 26px; }
.tags { margin-top: 12px; gap: 10px; }
.tags span, .type, .self-label {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    height: 32px;
    padding: 0 15px;
    border-radius: 11px;
    box-shadow: inset 0 1px 1px #fff7, 0 2px 4px #31538812;
}
.type { flex: none; height: 28px; color: white; background: linear-gradient(135deg, #70adce, #4875a2); letter-spacing: 1px; }
.deluxe { background: linear-gradient(120deg, #ff5298 4%, #9e53de 52%, #008eec); }
.difficulty { background: var(--level); color: white; text-shadow: 0 1px 2px #57284040; font-size: 17px; }
.difficulty.remaster { background: white; color: #7e22ce; border: 2px solid var(--level); text-shadow: none; }
.scope { color: #36597b; background: #5174a521; font-size: 15px; }
.dx-sort { color: #743604; background: linear-gradient(115deg, #ffe683, #ffb13c); font-size: 15px; }

/* 每条成绩（含页外自己）共享同一列宽，图标缺失只留空位。 */
.standings { display: grid; gap: 10px; }
.place { display: grid; grid-template-columns: 50px minmax(0, 1fr); align-items: center; gap: 12px; }
.medal {
    display: grid;
    place-items: center;
    height: 48px;
    border-radius: 15px;
    background: var(--medal, linear-gradient(140deg, #528eafbf, #28568ecc));
    color: white;
    border: 1.5px solid #ffffffbf;
    font-size: 24px;
    box-shadow: inset 0 2px 3px #fff6, inset 0 -3px 0 #1d3d7220, 0 4px 9px #2556872e;
    text-shadow: 0 2px 3px #162c655e;
}
.medal.long-rank { font-size: 17px; }
.medal:is([data-rank="1"], [data-rank="2"], [data-rank="3"]) {
    background: linear-gradient(125deg, transparent 19%, #fff4 20% 28%, transparent 29% 35%, #fff3 36% 39%, transparent 40%),
        linear-gradient(150deg, var(--shine), var(--metal) 60%, var(--edge));
    border-color: var(--shine);
    box-shadow: inset 0 2px 3px #fff8, inset 0 -3px 0 #653a1d1f, 0 4px 11px color-mix(in srgb, var(--metal) 48%, transparent);
    font-size: 26px;
}
.medal[data-rank="1"] { --shine: #fff39c; --metal: #ffb509; --edge: #f48a06; }
.medal[data-rank="2"] { --shine: #f2f8ff; --metal: #a2b4cd; --edge: #788cae; }
.medal[data-rank="3"] { --shine: #ffdbb2; --metal: #dc844c; --edge: #b8562a; }
.record {
    display: grid;
    grid-template-columns: 46px minmax(0, 1fr) 342px 84px 102px;
    gap: 14px;
    align-items: center;
    height: 68px;
    border-radius: 17px;
    padding: 0 15px;
}
.mine .record {
    background: linear-gradient(104deg, #ddfcffed, #f8ffffe3 52%, #fff4cfe8);
    border-color: #27bafc;
    box-shadow: inset 0 0 0 2px white, 0 0 0 1px #44ceff, 0 5px 17px #027ab743;
}
.mine .medal { background-color: #09b9dc; }
.portrait {
    position: relative;
    display: grid;
    place-items: center;
    width: 46px;
    height: 46px;
    border-radius: 50%;
    color: white;
    overflow: hidden;
    font-size: 23px;
    text-shadow: 0 1px 3px #0003;
    box-shadow: 0 0 0 2px white, 0 3px 9px #1b4f843d;
}
.portrait img { position: absolute; inset: 0; width: 100%; height: 100%; object-fit: cover; }
.name-line { gap: 7px; font-size: 17px; }
.self-label { flex: none; height: 20px; padding: 0 7px; font-size: 12px; background: #0c96dc; color: white; }
.rating { margin-top: 3px; font-size: 12px; color: #5d718e; gap: 5px; letter-spacing: .25px; }
.rating b { color: #395270; }
i { display: inline-block; width: 9px; height: 9px; border-radius: 50%; }
.scores, .dx-score, .badges { display: grid; align-items: center; }
.scores { grid-template-columns: 180px 148px; gap: 14px; white-space: nowrap; line-height: 1; }
.achievement { text-align: right; font-size: 33px; color: #0a5fb5; }
/* Torus 的数字字形宽度不一致，显式固定每一位，保持小数点纵向对齐。 */
.digit { display: inline-block; text-align: center; width: .61em; }
.achievement small { font-size: .59em; margin-left: 2px; }
.dx-score { grid-template-columns: 35px 44px 1fr; gap: 5px; color: #334966; font-size: 17px; }
.star img, .badges img, .grade { width: 100%; height: 100%; object-fit: contain; }
.star { height: 35px; }
.dx-score b { text-align: right; }
.maximum { color: #657993; font-size: 15px; }
.by-dx .scores { grid-template-columns: 192px 136px; }
.by-dx .dx-score { grid-column: 1; grid-row: 1; grid-template-columns: 41px 82px 1fr; font-size: 33px; color: #a35209; gap: 7px; }
.by-dx .maximum { font-size: 17px; }
.by-dx .star { height: 41px; }
.by-dx .achievement { grid-column: 2; font-size: 23px; }
.badges { grid-template-columns: 38px 38px; gap: 8px; }
.badges span { height: 38px; }
.grade { height: 48px; }
.divider { display: flex; align-items: center; justify-content: center; gap: 10px; }
.divider::before, .divider::after { content: ''; flex: 1; height: 2px; background: linear-gradient(to right, transparent, #fff); }
.divider::after { transform: rotate(180deg); }
h2 {
    color: white;
    border: 1px solid #ffffffb0;
    background: linear-gradient(120deg, #235486dc, #148aadf5);
    border-radius: 32px;
    padding: 6px 22px;
    box-shadow: 0 3px 9px #1a478526, inset 0 1px 1px #ffffff57;
    letter-spacing: 1px;
}
.divider h2 { font-size: 13px; padding: 4px 16px; }
.stats { margin-top: 32px; padding: 30px 21px 19px; position: relative; }
.stats h2 { position: absolute; top: 0; left: 50%; transform: translate(-50%, -50%); }
.stats h2::before, .stats h2::after { content: ''; display: inline-block; width: 6px; height: 6px; background: #acf7ff; transform: rotate(45deg); vertical-align: 3px; }
.stats h2::before { margin-right: 13px; }
.stats h2::after { margin-left: 13px; }
.metrics, .legend { display: grid; grid-template-columns: repeat(5, 1fr); gap: 10px; }
.metrics div {
    text-align: center;
    padding: 9px 0 7px;
    background: #ffffff94;
    border: 1.5px solid #ffffffe0;
    border-radius: 14px;
    box-shadow: 0 3px 9px #0d568009;
}
dt, h3 { color: #4c6483; font-size: 14px; }
dd { font-size: 24px; color: #1c3555; margin-top: 2px; }
.average, h3 { display: flex; align-items: center; gap: 6px; }
.average { justify-content: space-between; margin: 14px 0 6px; color: #203b5a; font-size: 19px; }
.track, .stack { background: #608dba29; border-radius: 9px; overflow: hidden; box-shadow: 0 0 0 1px #ffffffda; }
.track { height: 10px; }
.track div { height: 100%; background: linear-gradient(100deg, #ff496d, #ff479e 56%, #a05aff); border-radius: inherit; }
.distribution { margin-top: 15px; }
h3 svg { width: 17px; height: 17px; }
.stack { display: flex; height: 24px; margin: 8px 0; }
.stack div { overflow: hidden; white-space: nowrap; color: white; font-size: 14px; line-height: 24px; text-align: center; text-shadow: 0 1px 3px #051c5359; }
.legend li { display: flex; align-items: center; gap: 6px; font-size: 14px; color: #415876; }
.legend b { color: #192c47; font-size: 15px; }
.legend span { color: #627894; font-size: 13px; }
footer {
    display: flex;
    align-items: center;
    justify-content: space-between;
    margin-top: 16px;
    height: 45px;
    padding: 0 18px;
    border-radius: 15px;
    background: #122e55b5;
    backdrop-filter: blur(16px);
    border: 1px solid #ffffff9c;
    font-size: 14px;
    color: #fff;
}
footer b, footer em { color: #ffeb93; font-style: normal; }
footer span { font-size: 13px; letter-spacing: 1px; color: #d3f4ff; }

/* CiRCLE 的背景图层由 b50_themes.pcss 提供，群榜仅调整前景。 */
.theme-circle .glass { border-color: white; }
.theme-circle .version { filter: drop-shadow(0 4px 6px #72255e40); }
.theme-circle .type:not(.deluxe) { background: linear-gradient(135deg, #9268b7, #634384); }
.theme-circle .scope { color: #67265e; background: #d7388f1c; }
.theme-circle .medal {
    --medal: linear-gradient(145deg, #9262b6de, #563678ed);
    text-shadow: 0 2px 3px #37164466;
}
.theme-circle .mine .medal {
    --medal: linear-gradient(135deg, #ee3985, #982077);
    outline: 2px solid white;
    box-shadow: inset 0 2px 3px #fff8, inset 0 -3px 0 #64114921, 0 0 0 3px #ed398a, 0 5px 13px #b41f7459;
}
.theme-circle .mine .record {
    background: linear-gradient(105deg, #fff1f8fa, #fffdfdf2 43%, #fff1bef2);
    border-color: #ed3389;
    box-shadow: inset 0 0 0 2px white, 0 0 0 1px #ed3389, 0 0 0 3px #ffffffc9, 0 5px 16px #b41f7445;
}
.theme-circle .self-label {
    background: linear-gradient(125deg, #e51f78, #a01974);
    box-shadow: 0 0 0 1px white, 0 2px 5px #b41f7433;
}
.theme-circle .portrait { box-shadow: 0 0 0 2px white, 0 3px 9px #68256533; }
.theme-circle .achievement { color: #6325a1; }
.theme-circle .dx-score { color: #49365f; }
.theme-circle.by-dx .dx-score { color: #a3440b; }
.theme-circle :is(.rating, .maximum, .legend span) { color: #725c81; }
.theme-circle :is(.rating b, dt, h3, .legend li) { color: #57406c; }
.theme-circle :is(dd, .average, .legend b) { color: var(--ink); }
.theme-circle h2 {
    background: linear-gradient(135deg, #4f1d62, #d42a8e);
    border-color: white;
    box-shadow: 0 0 0 1px #ffffffbf, 0 5px 12px -3px #9a186673, inset 0 1px 1px #fff5;
}
.theme-circle .stats h2::before, .theme-circle .stats h2::after {
    background: #fff2b5;
    box-shadow: 0 0 6px #fff9d8;
}
.theme-circle .metrics div {
    background: linear-gradient(135deg, #ffffffd9, #fff8fbb3);
    border-color: white;
    box-shadow: 0 3px 9px #8c256113;
}
.theme-circle .track { background: #722a8c21; }
.theme-circle .track div { background: linear-gradient(100deg, #ff526f, #f42e9c 50%, #9849ed); }
.theme-circle footer {
    background: rgba(46, 20, 74, .78);
    border-color: #fff2fbd9;
    box-shadow: inset 0 1px 1px #ffffff38, 0 4px 12px #73185730;
}
.theme-circle footer :is(b, em) { color: #ffed82; }
.theme-circle footer span { color: #ffe0f4; }
</style>
