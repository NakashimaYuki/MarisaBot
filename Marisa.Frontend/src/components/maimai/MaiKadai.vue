<template>
    <MaiCardShell v-if="data" bg-key="MST" :accent="ACCENT" :width="1200" pad-bottom="pb-9">
        <div class="eyebrow">MARISA BOT · 课题</div>
        <div class="owner"><span>{{ data.Nickname }}</span> 的课题</div>

        <section v-for="(item, k) in data.Items" :key="item.Goal" class="kadai" :class="{'dx-goal': item.Goal === '五星'}"
                 :style="{'--goal': goalColor(item.Goal), '--outline': `url(#kadai-outline-${k})`}">
            <!-- 透明通道模糊后取阈值，得到各向同性的外扩描边；投影叠加在 1x 下粗细相差一倍 -->
            <svg v-if="isApGoal(item.Goal)" class="defs" aria-hidden="true">
                <filter :id="`kadai-outline-${k}`" x="-30%" y="-30%" width="160%" height="160%" color-interpolation-filters="sRGB">
                    <feGaussianBlur in="SourceAlpha" stdDeviation="1.6"/>
                    <feComponentTransfer result="ring"><feFuncA type="linear" slope="20" intercept="-0.6"/></feComponentTransfer>
                    <feFlood class="outline-flood"/>
                    <feComposite in2="ring" operator="in"/>
                    <feMerge><feMergeNode/><feMergeNode in="SourceGraphic"/></feMerge>
                </filter>
            </svg>
            <div class="sec-head">
                <div class="goal-title"><b>{{ item.Goal }}</b><span>课题</span></div>
                <div class="progress">
                    <div class="pips">
                        <i v-for="(c, i) in item.Charts" :key="i" :class="{on: c.Done}" :style="{'--step': STEPS[i].color}"/>
                    </div>
                    <div v-if="doneCount(item) === item.Charts.length" class="all-clear">全部完成</div>
                    <div v-else class="count"><b>{{ doneCount(item) }}</b><span>/ {{ item.Charts.length }}</span></div>
                </div>
            </div>
            <div class="byline">
                <span class="assigner"><span>{{ item.Assigner || '自己' }}</span>布置</span>
                <span class="dot">·</span><span>{{ dateOf(item.CreatedAt) }}</span>
                <span v-if="item.Filter" class="chip">{{ item.Filter }}</span>
            </div>

            <div v-if="data.ColdStart" class="hint">你还没有几首{{ item.Goal }}记录，先从这个水平里最容易的几首开始</div>

            <div class="steps">
                <div v-for="(c, i) in item.Charts" :key="`${c.Id}-${c.LevelIndex}`" class="step" :class="{done: c.Done}">
                    <div class="step-head">
                        <span class="step-tag" :style="{'--step': STEPS[i].color}">{{ STEPS[i].name }}</span>
                        <span class="diff-pill" :class="{light: c.LevelIndex === 4, bright: c.LevelIndex < 2}"
                              :style="{'--diff': DIFF_COLORS[c.LevelIndex]}">
                            {{ DIFF_NAMES[c.LevelIndex] }} {{ c.Level }}
                        </span>
                        <span class="const">{{ c.Constant.toFixed(1) }}</span>
                    </div>

                    <div class="cover-wrap">
                        <MaiCover :song-id="c.Id" :size="280" :frame-radius="22" :img-radius="16"/>
                        <img :src="typeBadgeSrc(c.Type)" class="type-badge" alt="">
                        <div v-if="c.Done" class="clear-badge">CLEAR</div>
                    </div>

                    <div ref="titleEls" class="title mai-title">{{ c.Title }}</div>

                    <div class="status">
                        <template v-if="c.Played">
                            <div class="ach" :class="{focus: ACH_TARGET[item.Goal] !== undefined}">
                                <span class="ach-int">{{ Math.floor(c.Achievement!) }}</span><span class="ach-frac">.{{ c.Achievement!.toFixed(4).split('.')[1] }}%</span>
                                <img :src="`${PIC}/rank_summary_${c.Rank}.png`" class="rank" alt="">
                            </div>
                            <div class="marks">
                                <img v-if="c.Fc" :src="`${PIC}/icon_${c.Fc}.png`" :class="{focus: isApGoal(item.Goal)}" alt="">
                                <span v-else class="empty-mark"/>
                                <img v-if="c.Fs" :src="`${PIC}/icon_${c.Fs}.png`" alt="">
                                <span v-else class="empty-mark"/>
                                <span class="dx" :class="{focus: item.Goal === '五星'}">
                                    <img v-if="star(c)" :src="`${PIC}/music_icon_dxstar_${star(c)}.png`" alt="">
                                    <b>{{ c.DxScore }}</b><small>/{{ c.MaxDx }}</small>
                                </span>
                            </div>
                        </template>
                        <div v-else class="unplayed">未游玩</div>
                    </div>

                    <div class="goal-row">
                        <span class="label">目标</span>
                        <img v-if="isApGoal(item.Goal)" :src="`${PIC}/icon_${item.Goal === 'AP+' ? 'app' : 'ap'}.png`" class="goal-icon" alt="">
                        <span v-else class="target">{{ targetText(item.Goal, c) }}</span>
                        <span class="gap">
                            <template v-if="c.Done">已达成</template>
                            <template v-else-if="c.Played">{{ gapText(item.Goal, c) }}</template>
                        </span>
                    </div>
                </div>
            </div>
        </section>

        <footer class="mt-9 flex justify-end"><span class="footer-text">MARISA BOT · KADAI</span></footer>
    </MaiCardShell>
</template>

<script setup lang="ts">
import {nextTick, ref, watch} from 'vue'
import axios from 'axios'
import {useRoute} from 'vue-router'
import {context_get} from '@/GlobalVars'
import {dxScoreStar} from '@/components/maimai/utils/ordinal'
import {DIFF_COLORS, DIFF_NAMES, typeBadgeSrc} from '@/components/maimai/utils/song_card'
import MaiCardShell from '@/components/maimai/MaiCardShell.vue'
import MaiCover from '@/components/maimai/MaiCover.vue'

interface KadaiChart {
    Id: number; Title: string; Type: string; LevelIndex: number; Level: string; Constant: number
    Played: boolean; Achievement: number | null; Rank: string | null; Fc: string | null; Fs: string | null
    DxScore: number | null; MaxDx: number; Done: boolean
}
interface KadaiItem { Goal: string; Filter: string; Assigner: string | null; CreatedAt: string; Charts: KadaiChart[] }
interface KadaiData { Nickname: string; ColdStart: boolean; Items: KadaiItem[] }

const PIC = '/assets/maimai/pic'
const ACCENT = '#ff9d3c'
const STEPS = [
    {name: '热身', color: '#3fbf6e'},
    {name: '进阶', color: '#f0a020'},
    {name: '挑战', color: '#ef4f5f'},
]
const GOAL_COLORS: Record<string, string> = {'SSS': '#f6c445', 'SSS+': '#ffb347', 'AP': '#ff8a3d', 'AP+': '#ff5fa2', '五星': '#ffd34e'}
const ACH_TARGET: Record<string, number> = {'SSS': 100, 'SSS+': 100.5}
const FC_NAMES: Record<string, string> = {'fc': 'FC', 'fcp': 'FC+', 'ap': 'AP', 'app': 'AP+'}

const route = useRoute()
const data = ref<KadaiData | null>(null)
axios.get(context_get, {params: {id: route.query.id, name: 'kadai'}})
    .then(res => { data.value = typeof res.data === 'string' ? JSON.parse(res.data) : res.data })

// 固定三列，按实际加载的字体在 30–22px 间缩字。布局宽度不受截图 zoom 影响。
const titleEls = ref<HTMLElement[]>([])
watch(data, async () => {
    await nextTick()
    await document.fonts.ready
    for (const el of titleEls.value) el.style.removeProperty('font-size')
    for (const el of titleEls.value) {
        if (el.clientWidth && el.scrollWidth > el.clientWidth) {
            const size = Math.max(22, Math.floor(30 * el.clientWidth / el.scrollWidth))
            el.style.fontSize = `${size}px`
        }
    }
})

function goalColor(goal: string) { return GOAL_COLORS[goal] ?? ACCENT }
function doneCount(item: KadaiItem) { return item.Charts.filter(c => c.Done).length }
function star(c: KadaiChart) { return dxScoreStar(c.DxScore ?? 0, c.MaxDx) }
function isApGoal(goal: string) { return goal === 'AP' || goal === 'AP+' }
// 五星与后端同为 DX × 100 ≥ MaxDx × 97
function fiveStarDx(c: KadaiChart) { return Math.ceil(c.MaxDx * 97 / 100) }
function targetText(goal: string, c: KadaiChart) {
    return goal === '五星' ? `DX ${fiveStarDx(c)}` : `${ACH_TARGET[goal]}%`
}
function gapText(goal: string, c: KadaiChart) {
    if (isApGoal(goal)) return `当前 ${FC_NAMES[c.Fc ?? ''] ?? '未 FC'}`
    if (goal === '五星') return `还差 ${fiveStarDx(c) - (c.DxScore ?? 0)}`
    return `还差 ${(ACH_TARGET[goal] - (c.Achievement ?? 0)).toFixed(4)}%`
}
function dateOf(text: string) {
    const d = new Date(text)
    return `${d.getFullYear()}.${d.getMonth() + 1}.${d.getDate()}`
}
</script>

<style scoped lang="postcss" src="@/assets/css/maimai/song_card.pcss"/>

<style scoped lang="postcss">
.eyebrow {
    font: 700 14px 'Torus', 'Microsoft YaHei', sans-serif;
    letter-spacing: .32em;
    color: #ffffffa6;
}

.owner, .assigner {
    display: flex;
    align-items: baseline;
    gap: .3em;
    min-width: 0;
    white-space: nowrap;
}

.owner {
    margin-top: 8px;
    font: 900 34px 'Microsoft YaHei', sans-serif;
}

.owner span, .assigner span {
    overflow: hidden;
    text-overflow: ellipsis;
}

.kadai { margin-top: 36px; }
.kadai + .kadai { margin-top: 50px; }

.sec-head {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 24px;
}

.goal-title {
    display: flex;
    align-items: baseline;
    gap: 14px;
    font: 900 36px/1 'Microsoft YaHei', sans-serif;
}

.goal-title b {
    font: 900 56px/70px 'SEGA NewRodin', sans-serif;
    color: var(--goal);
    text-shadow: 0 2px 4px #0004;
}

.dx-goal .goal-title b {
    font: 900 62px/70px 'Microsoft YaHei', sans-serif;
}

.progress {
    display: grid;
    grid-template-columns: 154px 140px;
    column-gap: 18px;
    align-items: center;
}

.pips {
    display: flex;
    gap: 8px;
}

.pips i {
    width: 46px;
    height: 11px;
    border-radius: 6px;
    background: #ffffff26;
}

.pips i.on { background: var(--step); }

.count {
    text-align: right;
    font: 700 24px/1 'SEGA NewRodin', sans-serif;
}

.count b { font-size: 46px; color: var(--goal); }
.count span { margin-left: 8px; color: #ffffffbf; }

.all-clear {
    padding-bottom: 2px;
    border-radius: 24px;
    text-align: center;
    font: 900 25px/44px 'Microsoft YaHei', sans-serif;
    color: #291322;
    background: var(--goal);
}

.byline {
    display: flex;
    align-items: center;
    gap: 10px;
    margin-top: 10px;
    font: 700 24px 'Torus', 'Microsoft YaHei', sans-serif;
    color: #ffffffc9;
    white-space: nowrap;
}

.assigner { font: 700 22px 'Microsoft YaHei', sans-serif; }
.byline .dot { opacity: .6; }

.chip {
    padding: 2px 13px 3px;
    border-radius: 16px;
    font-size: 20px;
    background: #ffffff14;
    box-shadow: inset 0 0 0 1px #ffffff24;
}

.hint {
    margin-top: 16px;
    padding: 10px 18px;
    border-radius: 14px;
    font: 700 22px 'Torus', 'Microsoft YaHei', sans-serif;
    color: #ffffffde;
    background: #ffffff14;
}

.steps {
    display: grid;
    grid-template-columns: repeat(3, minmax(0, 1fr));
    gap: 24px;
    margin-top: 20px;
}

.step {
    display: flex;
    flex-direction: column;
    min-width: 0;
    padding: 18px 18px 16px;
    border-radius: 24px;
    background: linear-gradient(165deg, #ffffff18, #ffffff0c);
    box-shadow: inset 0 1px 0 #ffffff26, inset 0 0 0 1px #ffffff17, 0 8px 20px #0002;
}

.step.done {
    background-color: color-mix(in srgb, var(--goal) 6%, transparent);
    box-shadow: inset 0 1px 0 #ffffff1f, inset 0 0 0 1.75px color-mix(in srgb, var(--goal) 62%, transparent), 0 8px 20px #0002;
}

.step-head {
    display: grid;
    grid-template-columns: 64px 1fr 60px;
    align-items: center;
    column-gap: 6px;
    margin-bottom: 16px;
    white-space: nowrap;
}

.step-tag {
    display: flex;
    align-items: center;
    gap: 8px;
    padding-bottom: 2px;
    font: 900 22px/30px 'Microsoft YaHei', sans-serif;
}

.step-tag::before {
    content: '';
    width: 12px;
    height: 12px;
    margin-top: 2px;
    border-radius: 50%;
    background: var(--step);
}

.diff-pill {
    justify-self: end;
    padding: 0 10px;
    border-radius: 15px;
    font: 700 16px/30px 'SEGA NewRodin', sans-serif;
    color: #fff;
    background: color-mix(in srgb, var(--diff) 64%, #14091b);
}

.diff-pill.bright { background: color-mix(in srgb, var(--diff) 55%, #14091b); }
.diff-pill.light { color: #471c67; background: var(--diff); }
.const { text-align: right; font: 700 20px 'SEGA NewRodin', sans-serif; }

.cover-wrap {
    position: relative;
    align-self: center;
}

.type-badge {
    position: absolute;
    top: 14px;
    left: 14px;
    height: 26px;
    filter: drop-shadow(0 2px 4px #0005);
}

.clear-badge {
    position: absolute;
    left: 50%;
    bottom: -6px;
    transform: translateX(-50%);
    padding: 0 16px;
    border-radius: 15px;
    font: 900 20px/29px 'Torus', sans-serif;
    letter-spacing: .1em;
    color: #291322;
    background: var(--goal);
    box-shadow: 0 2px 6px #0004;
}

.title {
    margin: 14px 0 0;
    padding: 0;
    font-size: 30px;
    line-height: 42px;
    text-overflow: ellipsis;
}

.status {
    display: grid;
    grid-template-rows: 40px 46px;
    row-gap: 8px;
    margin: 10px 0 14px;
}

.ach {
    display: flex;
    align-items: baseline;
    align-self: center;
    font: 700 36px/1 'Torus', sans-serif;
}

.ach.focus {
    font-size: 42px;
    color: var(--goal);
}

.dx-goal .ach { color: #ffffffc9; }
.ach-frac { font-size: .7em; }
.rank { height: 30px; margin-left: auto; align-self: center; }

.marks {
    display: flex;
    align-items: center;
    gap: 8px;
}

.marks > img { height: 40px; }

.empty-mark {
    width: 38px;
    height: 38px;
    border-radius: 50%;
    background: #ffffff0d;
    box-shadow: inset 0 0 0 1.5px #ffffff26;
}

.defs { position: absolute; width: 0; height: 0; }
.outline-flood { flood-color: var(--goal); }

/* 只有真实 FC/AP 徽章沿透明通道描边，保留右上角的加号。 */
.marks > img.focus {
    height: 46px;
    filter: var(--outline);
}

.dx {
    display: flex;
    align-items: baseline;
    margin-left: auto;
    font: 700 24px 'Torus', sans-serif;
}

.dx.focus b {
    font: 900 29px/1 'SEGA NewRodin', sans-serif;
    color: var(--goal);
}

.dx img {
    align-self: center;
    width: 36px;
    height: 36px;
    object-fit: contain;
    margin-right: 4px;
}

.dx.focus img { width: 42px; height: 42px; }
.dx small { font-size: 18px; color: #ffffffad; }
.dx.focus small { margin-left: 2px; }

.unplayed {
    grid-row: 1 / -1;
    display: grid;
    place-items: center;
    font: 900 28px 'Microsoft YaHei', sans-serif;
    color: #ffffffb3;
}

.goal-row {
    display: flex;
    align-items: center;
    gap: 7px;
    height: 52px;
    margin-top: auto;
    padding: 0 12px;
    border-radius: 14px;
    background: #09061163;
    font: 700 22px 'Torus', 'Microsoft YaHei', sans-serif;
    white-space: nowrap;
}

.goal-row .label {
    font: 700 20px 'Microsoft YaHei', sans-serif;
    color: #ffffffa6;
}

.goal-icon { height: 34px; }
.target { color: #fff; }

.goal-row .gap {
    margin-left: auto;
    font-size: 24px;
    color: var(--goal);
}

.step.done .goal-row .gap {
    font: 700 21px 'Microsoft YaHei', sans-serif;
    color: color-mix(in srgb, var(--goal) 60%, #fff);
}

.footer-text { letter-spacing: .28em; color: #ffffff80; }
</style>
