<script setup lang="ts">
import {computed, ref} from "vue";
import axios from "axios";
import {context_get} from "@/GlobalVars";
import {useRoute} from "vue-router";

interface FribergCell {
    Value: string | number;
    Status: string;
    Arrow: string;
}

interface FribergRow {
    Title: FribergCell;
    Artist: FribergCell;
    Genre: FribergCell;
    Version: FribergCell;
    Constant: FribergCell;
    Bpm: FribergCell;
    Extra: FribergCell;
}

const route = useRoute()
const id = route.query.id

const loaded = ref(false)
const failed = ref(false)
const game = ref('')
const rows = ref<FribergRow[]>([])
const tries = ref({Tries: 0, Max: 0, Difficulty: 0})
const isMai = computed(() => game.value === 'maimai')

axios.all([
    axios.get(context_get, {params: {id, name: 'FribergGame'}}),
    axios.get(context_get, {params: {id, name: 'FribergRows'}}),
    axios.get(context_get, {params: {id, name: 'FribergTries'}}),
]).then(([mode, guesses, attempts]) => {
    if (!mode.data || !Array.isArray(guesses.data) || !attempts.data) {
        failed.value = true
        return
    }
    game.value = mode.data
    rows.value = guesses.data
    tries.value = attempts.data
}).catch(() => {
    failed.value = true
}).finally(() => {
    loaded.value = true
})

const columns = computed<{key: keyof FribergRow, label: string}[]>(() => [
    {key: 'Title',    label: '曲名'},
    {key: 'Artist',   label: '作者'},
    {key: 'Genre',    label: '流派'},
    {key: 'Version',  label: '版本'},
    {key: 'Constant', label: 'MAS 定数'},
    {key: 'Bpm',      label: 'BPM'},
    {key: 'Extra',    label: isMai.value ? 'Re:M' : 'ULT'},
])

const difficultyNames = ['初级', '中级', '上级', '超上级']
const statusLabels = {correct: '命中', near: '接近', wrong: '未命中'}
const directionLabels = {'↑': '更高', '↓': '更低', '←': '更早', '→': '更晚'}
</script>

<template>
    <main v-if="loaded" class="friberg" :class="game">
        <header class="game-header">
            <div class="game-brand">
                <svg v-if="isMai" class="game-icon" viewBox="0 0 60 60" aria-hidden="true">
                    <circle cx="30" cy="30" r="26" stroke-opacity=".25" />
                    <circle cx="30" cy="30" r="26" stroke-width="5" stroke-dasharray="8.4 12.02" transform="rotate(-9 30 30)" />
                    <circle cx="30" cy="30" r="19" stroke-width="1.5" />
                    <path class="secondary" d="M30 11a19 19 0 0 1 19 19M30 49a19 19 0 0 1-19-19" stroke-width="3" />
                    <path d="M26 36V24l12-3v12M26 28l12-3" />
                    <g fill="currentColor" stroke="none">
                        <ellipse cx="23" cy="36" rx="4.3" ry="3.5" />
                        <ellipse cx="35" cy="33" rx="4.3" ry="3.5" />
                    </g>
                </svg>
                <svg v-else-if="!failed" class="game-icon" viewBox="0 0 60 60" aria-hidden="true">
                    <path d="M5 50 18 9h24l13 41zM26 9l-5 41M34 9l5 41" stroke-opacity=".5" />
                    <path d="M15 31h8m1-12h10m4 7h7" stroke-width="5" />
                    <path class="secondary" d="M3 43h54M19 52h22" stroke-width="4" />
                    <path d="M5 23 10 8m40 0 5 15" />
                </svg>
                <div>
                    <div class="game-title">
                        <h1>弗一把</h1>
                        <span v-if="!failed" class="mode">{{ isMai ? '舞萌 DX' : '中二节奏' }}</span>
                    </div>
                    <p class="game-subtitle">FRIBERG · MUSIC DEDUCTION</p>
                </div>
            </div>
            <div v-if="!failed" class="round-info">
                <span class="difficulty">
                    <svg viewBox="0 0 20 18" width="20" height="18" fill="currentColor" aria-hidden="true">
                        <rect v-for="n in 4" :key="n" :x="(n - 1) * 5" :y="17 - n * 4" width="3.5"
                              :height="n * 4" rx="1" :opacity="n <= tries.Difficulty + 1 ? 1 : 0.25" />
                    </svg>
                    {{ difficultyNames[tries.Difficulty] }}
                </span>
                <div class="attempts">
                    <div class="counter">剩余 <strong>{{ tries.Tries }}</strong> / {{ tries.Max }}</div>
                    <div v-if="tries.Max > 0" class="segments" aria-hidden="true">
                        <span v-for="n in tries.Max" :key="n" :class="{available: n <= tries.Tries}" />
                    </div>
                </div>
            </div>
        </header>

        <div v-if="failed" class="message-panel" role="alert">
            <strong>猜歌数据加载失败</strong>
            请稍后重试
        </div>
        <template v-else>
            <div class="board-grid" role="table" aria-label="猜歌线索">
                <div class="clue-row headings" role="row">
                    <div v-for="c in columns" :key="c.key" role="columnheader">{{ c.label }}</div>
                </div>
                <div v-for="(row, i) in rows" :key="i" class="clue-row" role="row">
                    <div v-for="c in columns" :key="c.key" class="cell" role="cell"
                         :class="[c.key, row[c.key].Status]">
                        <span class="mobile-label">{{ c.label }}</span>
                        <div class="clue">
                            <span class="cell-value">{{ row[c.key].Value }}</span>
                            <span v-if="row[c.key].Arrow" class="arrow">{{ row[c.key].Arrow }}</span>
                        </div>
                    </div>
                </div>
                <div v-if="rows.length === 0" class="message-panel" role="row">
                    <svg viewBox="0 0 36 36" width="36" height="36" fill="none" stroke="currentColor"
                         stroke-width="2" stroke-linecap="round" aria-hidden="true">
                        <circle cx="15" cy="15" r="12" />
                        <path d="m24 24 8 8M10 14v3m5-7v11m5-9v7" />
                    </svg>
                    <strong>等待第一次猜测…</strong>
                    发送曲名后将在这里显示推理线索
                </div>
            </div>
            <footer class="legend">
                <div class="legend-group">
                    <span v-for="(label, status) in statusLabels" :key="status">
                        <i class="swatch" :class="status" />{{ label }}
                    </span>
                </div>
                <div class="legend-group">
                    <span v-for="(label, direction) in directionLabels" :key="direction">
                        <b class="arrow">{{ direction }}</b>{{ label }}
                    </span>
                </div>
            </footer>
        </template>
    </main>
</template>

<style scoped>
.friberg {
    --accent: #ff88b9;
    --secondary: #ffb48a;
    --base: #171427;
    --display: 'Torus', 'Microsoft YaHei', 'PingFang SC', sans-serif;
    width: 1152px;
    box-sizing: border-box;
    padding: 0 32px 8px;
    background:
        radial-gradient(ellipse 500px 220px at 10% 0, color-mix(in srgb, var(--accent) 14%, transparent), transparent),
        radial-gradient(ellipse 560px 240px at 85% 0, color-mix(in srgb, var(--secondary) 13%, transparent), transparent),
        var(--base);
    color: #f6f7ff;
    font-family: 'Microsoft YaHei', 'PingFang SC', sans-serif;
    font-variant-numeric: tabular-nums;
    word-break: normal;
    overflow-wrap: break-word;
}

.chunithm {
    --accent: #61d9ff;
    --secondary: #a694ff;
    --base: #101827;
}

.game-header,
.game-brand,
.game-title,
.round-info,
.difficulty,
.counter,
.legend,
.legend-group,
.legend-group > span {
    display: flex;
    align-items: center;
}

.game-header {
    position: relative;
    isolation: isolate;
    min-height: 90px;
    padding: 15px 0;
    justify-content: space-between;
    border-bottom: 1px solid rgb(255 255 255 / 12%);
}

.game-header::before {
    content: '';
    position: absolute;
    z-index: -1;
    inset: 0;
    pointer-events: none;
    opacity: .13;
}

.maimai .game-header::before {
    background:
        radial-gradient(circle at 76% -60px, transparent 122px, var(--accent) 123px 125px, transparent 126px),
        repeating-radial-gradient(circle at 76% -60px, transparent 0 23px, var(--secondary) 24px, transparent 25px 46px);
    mask-image: linear-gradient(100deg, transparent 45%, #000 63%, transparent);
}

.chunithm .game-header::before {
    background:
        linear-gradient(112deg, transparent 57%, var(--secondary) 57% 58%, transparent 58% 59%, var(--accent) 59% 59.3%, transparent 59.3%),
        repeating-linear-gradient(112deg, transparent 0 29px, var(--accent) 30px 31px, transparent 32px);
    mask-image: linear-gradient(100deg, transparent 35%, #000 63%, transparent);
}

.game-brand {
    gap: 14px;
}

.game-icon {
    width: 58px;
    height: 58px;
    flex: none;
    color: var(--accent);
    fill: none;
    stroke: currentColor;
    stroke-width: 2.5;
    stroke-linecap: round;
    stroke-linejoin: round;
}

.secondary {
    stroke: var(--secondary);
}

.game-title {
    gap: 12px;
}

h1 {
    font: 900 36px/1.15 'Resource Han Rounded', 'Microsoft YaHei', 'PingFang SC', sans-serif;
    letter-spacing: .04em;
}

.mode,
.difficulty {
    font: 700 16px/1.4 var(--display);
    color: var(--accent);
}

.mode {
    border-radius: 20px;
    padding: 3px 12px;
    background: color-mix(in srgb, var(--accent) 12%, transparent);
    border: 1px solid color-mix(in srgb, var(--accent) 35%, transparent);
}

.chunithm .mode {
    border-radius: 9px 3px;
}

.game-subtitle {
    margin-top: 4px;
    font: 700 12px/1.2 var(--display);
    letter-spacing: .17em;
    color: #c0c1da;
}

.round-info {
    gap: 22px;
}

.difficulty {
    gap: 8px;
    color: #f7f6ff;
}

.difficulty svg {
    color: var(--secondary);
}

.attempts {
    padding-left: 22px;
    border-left: 1px solid rgb(255 255 255 / 18%);
}

.counter {
    justify-content: center;
    gap: 8px;
    color: #d5d8ed;
    font: 700 18px/1 var(--display);
    font-variant-numeric: tabular-nums;
}

.counter strong {
    color: var(--accent);
    font-size: 32px;
    font-weight: 700;
}

.segments {
    display: flex;
    gap: 4px;
    width: 132px;
    margin-top: 7px;
}

.segments span {
    flex: 1;
    height: 6px;
    border-radius: 6px;
    background: rgb(255 255 255 / 16%);
}

.segments .available {
    background: var(--accent);
}

/* 所有轮次共用列轨道，行高由最长的线索决定。 */
.board-grid {
    display: grid;
    grid-template-columns: 248px 274px 122px 140px 94px 84px 90px;
    gap: 6px;
}

.clue-row {
    display: grid;
    grid-column: 1 / -1;
    grid-template-columns: subgrid;
}

.headings {
    align-items: center;
    height: 34px;
    padding-top: 6px;
    text-align: center;
    color: #c5c9e0;
    font: 700 15px/1.4 var(--display);
    letter-spacing: .04em;
}

.headings > :nth-child(-n+2) {
    padding-left: 14px;
    text-align: left;
}

.cell {
    display: flex;
    flex-direction: column;
    justify-content: center;
    min-width: 0;
    min-height: 60px;
    padding: 9px 6px;
    border-radius: 9px;
    text-align: center;
    font: 700 16px/1.4 var(--display);
}

.cell, .swatch {
    --edge: #8191b4;
    background: #20293d;
    color: #e4ebfa;
    box-shadow: inset 0 1px rgb(255 255 255 / 10%),
                inset 0 0 0 1px color-mix(in srgb, var(--edge) 32%, transparent);
}

.correct {
    --edge: #66e7af;
    background: #146046;
    color: #e2fff1;
}

.near {
    --edge: #ffca67;
    background: #77501b;
    color: #fff1c7;
}

.clue {
    display: flex;
    align-items: center;
    justify-content: center;
    gap: 5px;
    min-width: 0;
}

.cell-value {
    min-width: 0;
    max-width: 100%;
    white-space: normal;
    text-wrap: balance;
}

.Title, .Artist {
    padding-inline: 14px;
    text-align: left;
    font: 700 18px/1.4 'Noto Sans', Meiryo, 'Microsoft YaHei', 'PingFang SC', sans-serif;
}

.Title .clue, .Artist .clue {
    justify-content: flex-start;
}

.Artist {
    font: 500 17px/1.4 'Segoe UI', Meiryo, 'Microsoft YaHei', 'PingFang SC', sans-serif;
    word-break: keep-all;
}

.Constant, .Bpm, .Extra {
    font: 700 20px/1.4 'Torus', Consolas, 'Microsoft YaHei', 'PingFang SC', sans-serif;
    font-variant-numeric: tabular-nums;
}

.arrow {
    display: inline-grid;
    place-items: center;
    flex: none;
    width: 21px;
    height: 21px;
    border-radius: 6px;
    background: rgb(5 10 25 / 40%);
    box-shadow: inset 0 0 0 1px rgb(255 255 255 / 20%);
    color: #fff;
    font: 700 17px/1 'Noto Sans Symbols', Consolas, sans-serif;
    -webkit-text-stroke: .6px currentColor;
}

.mobile-label {
    display: none;
}

.message-panel {
    grid-column: 1 / -1;
    display: grid;
    justify-items: center;
    gap: 7px;
    padding: 28px 12px;
    border-radius: 12px;
    border: 1px dashed rgb(198 205 246 / 25%);
    background: rgb(95 107 159 / 10%);
    text-align: center;
    color: #bdc6df;
    font-size: 15px;
}

.message-panel svg {
    color: var(--accent);
}

.message-panel strong {
    color: #f4f6ff;
    font-size: 19px;
}

.legend {
    min-height: 48px;
    justify-content: space-between;
    color: #c6cce0;
    font-size: 14px;
}

.legend-group {
    gap: 22px;
}

.legend-group > span {
    gap: 7px;
}

.swatch {
    width: 13px;
    height: 13px;
    border-radius: 50%;
    border: 1px solid var(--edge);
}

/* 从 200px 起才启用网页布局，保留机器人 1×1 初始视口的七列画布。 */
@media (min-width: 200px) and (max-width: 1151px) {
    .friberg {
        width: 100%;
        min-height: 100dvh;
        padding-inline: 12px;
    }

    .game-header, .legend, .legend-group {
        flex-wrap: wrap;
        gap: 10px 16px;
    }

    .board-grid {
        grid-template-columns: repeat(10, minmax(0, 1fr));
        margin-block: 12px;
        row-gap: 14px;
    }

    .headings {
        display: none;
    }

    .clue-row {
        row-gap: 5px;
    }

    .cell {
        grid-column: span 2;
        padding: 8px;
        font-size: 16px;
    }

    .Title, .Artist {
        grid-column: span 5;
    }

    .mobile-label {
        display: block;
        font: 700 12px/1.5 var(--display);
        opacity: .8;
    }
}

@media (min-width: 200px) and (max-width: 559px) {
    .game-header {
        flex-direction: column;
    }

    .game-icon {
        width: 42px;
        height: 42px;
    }

    h1 {
        font-size: 28px;
    }

    .game-subtitle {
        font-size: 10px;
    }

    .board-grid {
        grid-template-columns: repeat(6, minmax(0, 1fr));
    }

    .Title, .Artist {
        grid-column: 1 / -1;
    }

    .Genre, .Version {
        grid-column: span 3;
    }

    .legend, .legend-group {
        justify-content: center;
        gap: 8px 12px;
        font-size: 13px;
    }
}

@media (min-width: 200px) and (max-width: 299px) {
    .game-brand, .round-info, .game-title {
        flex-direction: column;
        gap: 6px;
        text-align: center;
    }

    .attempts {
        padding: 0;
        border: none;
    }

    .cell {
        grid-column: span 3;
        padding-inline: 4px;
    }

    .Title, .Artist, .Genre, .Version, .Extra {
        grid-column: 1 / -1;
    }
}
</style>
