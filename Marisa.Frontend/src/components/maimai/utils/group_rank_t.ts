import {achievementOrdinal, dxScoreStar} from './ordinal'

export interface GroupRankDist {
    sssp: number
    sss: number
    ssp: number
    ss: number
    other: number
}

export interface GroupFcDist {
    none: number
    fc: number
    fcp: number
    ap: number
    app: number
}

export interface GroupRankStats {
    playedCount: number
    apRate: number
    fcRate: number
    avgDxScore: number
    maxDxScore: number
    stdDev: number
    avgAchievement: number
    rankDist: GroupRankDist
    fcDist: GroupFcDist
}

export interface GroupRankEntry {
    rank: number
    nickname: string
    avatarUrl: string
    rating: number
    achievement: number
    dxScore: number
    maxDxScore: number
    dxStar: number
    fc: string
    fs: string
    rate: string
    isSelf: boolean
}

export interface GroupRankPayload {
    songId: number
    title: string
    chartType: 'SD' | 'DX'
    levelIndex: number
    levelLabel: string
    ds: number
    versionLogo: string
    versionName: string
    sortMode: 'achievement' | 'dx'
    page: number
    pageCount: number
    pageSize: number
    totalRanked: number
    totalMembers: number
    requesterJoined: boolean
    theme?: string
    entries: GroupRankEntry[]
    selfEntry?: GroupRankEntry | null
    stats: GroupRankStats
}

const levels = ['Basic', 'Advanced', 'Expert', 'Master', 'Re:Master']
const rates = ['d', 'c', 'b', 'bb', 'bbb', 'a', 'aa', 'aaa', 's', 'sp', 'ss', 'ssp', 'sss', 'sssp']

function numeric(value: unknown, fallback = 0): number {
    if (typeof value !== 'number' && !(typeof value === 'string' && value.trim())) return fallback
    return Number.isFinite(+value) ? Math.max(0, +value) : fallback
}

function count(value: unknown, fallback = 0) {
    return Math.trunc(numeric(value, fallback))
}

function text(value: unknown) {
    return typeof value === 'string' ? value.trim() : ''
}

function slug(value: unknown, valid: string[], fallback = '') {
    const key = text(value).toLowerCase()
    return valid.includes(key) ? key : fallback
}

// 百分数优先。只有人数支持小数口径且更接近该解释时才换算，保留真实的 1%。
export function formatPct(value: number, hits: number, played: number): string {
    if (played > 0 && hits > 0 && value > 0 && value <= 1) {
        const expected = hits * 100 / played
        const error = Math.abs(value * 100 - expected)
        if (error <= 0.051 && error < Math.abs(value - expected)) return (value * 100).toFixed(1)
    }
    return value.toFixed(1)
}

function normalizeStats(stats: Partial<GroupRankStats> = {}): GroupRankStats {
    const r = stats.rankDist
    const f = stats.fcDist
    const rankDist = {
        sssp: count(r?.sssp), sss: count(r?.sss), ssp: count(r?.ssp), ss: count(r?.ss), other: count(r?.other),
    }
    const fcDist = {
        none: count(f?.none), fc: count(f?.fc), fcp: count(f?.fcp), ap: count(f?.ap), app: count(f?.app),
    }
    const playedCount = count(stats.playedCount)
    const ap = fcDist.ap + fcDist.app
    return {
        playedCount, rankDist, fcDist,
        apRate: numeric(stats.apRate, playedCount ? ap * 100 / playedCount : 0),
        fcRate: numeric(stats.fcRate, playedCount ? (ap + fcDist.fc + fcDist.fcp) * 100 / playedCount : 0),
        avgDxScore: numeric(stats.avgDxScore),
        maxDxScore: count(stats.maxDxScore),
        stdDev: numeric(stats.stdDev),
        avgAchievement: numeric(stats.avgAchievement),
    }
}

function normalizeEntry(entry: Partial<GroupRankEntry>, rank: number, maxDx: number): GroupRankEntry {
    const achievement = numeric(entry.achievement)
    const dxScore = count(entry.dxScore)
    const maxDxScore = count(entry.maxDxScore) || maxDx
    const star = numeric(entry.dxStar, -1)
    return {
        rank: count(entry.rank) || rank,
        nickname: text(entry.nickname) || 'Guest',
        avatarUrl: text(entry.avatarUrl),
        rating: count(entry.rating),
        achievement, dxScore, maxDxScore,
        dxStar: Number.isInteger(star) && star >= 0 && star <= 5 ? star : dxScoreStar(dxScore, maxDxScore),
        fc: slug(entry.fc, ['fc', 'fcp', 'ap', 'app']),
        fs: slug(entry.fs, ['sync', 'fs', 'fsp', 'fsd', 'fsdp', 'fdx', 'fdxp']),
        rate: slug(entry.rate, rates, rates[achievementOrdinal(achievement)]),
        isSelf: entry.isSelf === true,
    }
}

export function normalizeGroupRank(input: unknown): GroupRankPayload {
    const data: Partial<GroupRankPayload> = typeof input === 'string' ? JSON.parse(input) : input
    if (!data || !Array.isArray(data.entries)) throw new Error('群榜数据格式错误')
    const stats = normalizeStats(data.stats ?? {})
    const page = count(data.page) || 1
    const pageSize = count(data.pageSize) || 10
    const offset = (page - 1) * pageSize
    const entries = data.entries.map((entry, i) => normalizeEntry(entry, offset + i + 1, stats.maxDxScore))
    const totalRanked = count(data.totalRanked, stats.playedCount || offset + entries.length)
    const songId = count(data.songId)
    const rawLevelLabel = text(data.levelLabel)
    const isUtage = songId > 100000 || rawLevelLabel === '宴'
    const byLabel = levels.findIndex(label => label.toLowerCase() === rawLevelLabel.toLowerCase())
    const levelIndex = Math.min(4, count(data.levelIndex, Math.max(0, byLabel)))
    return {
        songId,
        title: text(data.title) || '—',
        chartType: text(data.chartType).toUpperCase() === 'DX' ? 'DX' : 'SD',
        levelIndex, levelLabel: isUtage ? (rawLevelLabel || '宴') : levels[levelIndex], ds: numeric(data.ds),
        versionLogo: text(data.versionLogo), versionName: text(data.versionName),
        sortMode: text(data.sortMode).toLowerCase() === 'dx' ? 'dx' : 'achievement',
        page, pageSize, totalRanked,
        pageCount: count(data.pageCount) || Math.max(1, Math.ceil(totalRanked / pageSize)),
        totalMembers: count(data.totalMembers, totalRanked),
        requesterJoined: data.requesterJoined === true,
        theme: text(data.theme),
        entries, stats,
        selfEntry: data.selfEntry ? {...normalizeEntry(data.selfEntry, totalRanked, stats.maxDxScore), isSelf: true} : null,
    }
}

// 离线演示头像。用不同耳型、毛色和表情组合一组街机小动物。
function demoAvatar(i: number) {
    const [sky, fur, ear] = [
        ['9b81eb', '423e62', 'ffb4ce'], ['24b9cb', 'fff9e7', 'ffad94'],
        ['739ef9', 'dfefff', '8796f5'], ['f7af49', 'ffdc95', 'cf8149'],
        ['7f79ec', 'faf9ff', 'b697ff'], ['64c9df', '344d8f', '95caea'],
        ['fe91ae', 'fff1d2', 'ff976f'], ['44c6a9', 'fffafa', 'a87962'],
        ['8ba1d7', '303954', '7887b4'], ['fc966d', 'ffe6b7', 'd67958'],
        ['55b7ec', 'f8fbff', 'b3c8fe'], ['e580ac', 'ffcfc6', 'cf658d'],
        ['28bcf9', 'f4faff', '58b0e7'], ['64caa5', 'fffde5', 'f0a473'],
        ['ae85d3', 'ffdfec', 'e590ba'],
    ][i]
    const ears = [
        '<path d="M12 33 12 9Q12 5 16 7L34 20Z"/><path fill="#'+ear+'" d="M16 23 16 12 26 19Z"/>',
        '<ellipse cx="18" cy="17" rx="10" ry="16" transform="rotate(-22 18 17)"/><ellipse cx="17" cy="14" rx="5" ry="10" fill="#'+ear+'" transform="rotate(-22 17 14)"/>',
        '<circle cx="15" cy="19" r="11"/><circle cx="15" cy="19" r="7" fill="#'+ear+'"/>',
    ][i % 3]
    const eye = i % 4 === 1
        ? '<path d="M18 38q4-8 8 0" fill="none" stroke="#273353" stroke-width="3" stroke-linecap="round"/>'
        : '<ellipse cx="22" cy="36" rx="3.3" ry="4.6" fill="#273353"/><circle cx="23" cy="34" r="1.4" fill="white"/>'
    const side = ears + '<ellipse cx="18" cy="42" rx="5" ry="2.6" fill="#ff99a8"/>' + eye
    const accessory = [
        '<path fill="#ffdc59" d="m46 14 2 5 6 1-5 4 1 5-5-3-5 2 2-5-4-5 6 1z"/>',
        '<path fill="#ff718e" d="M46 29C27 17 43 10 46 18 50 10 64 17 46 29"/>',
        '<path fill="#ffbe26" d="M46 12h8l-7 8h6L41 32l3-9h-5z"/>',
        '<path fill="#fc7799" d="M46 21l-8-6v13l8-5 8 5V15z"/><circle cx="46" cy="22" r="3" fill="#fb5e8c"/>',
    ][i % 4]
    const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">
        <path fill="#${sky}" d="M0 0h64v64H0z"/><path fill="#fff" opacity=".3" d="M0 45 55 0h9v21L9 64H0z"/>
        <g fill="#${fur}"><ellipse cx="32" cy="38" rx="27" ry="24"/>
        <path fill="#fff9ee" d="M9 40Q9 20 32 29Q55 20 55 40A23 17 0 0 1 9 40"/>
        ${side}<g transform="translate(64 0) scale(-1 1)">${side}</g></g>
        <path d="M26 42q2 5 6 0 4 5 6 0" fill="none" stroke="#58394a" stroke-width="2" stroke-linecap="round"/>
        <path fill="#${sky}" stroke="white" stroke-width="1.5" d="M8 36a24 24 0 0 1 48 0h-3a21 21 0 0 0-42 0zM3 34h9v15H3zm49 0h9v15h-9z"/>
        <g stroke="white" stroke-width="1.3" stroke-linejoin="round">${accessory}</g>
        <path fill="#${ear}" d="M10 64q2-10 22-7 20-3 22 7"/>
    </svg>`
    return 'data:image/svg+xml,' + encodeURIComponent(svg)
}

const players: [string, number, number, number, string, string][] = [
    ['ハジミ', 16248, 101,      2598, 'app', 'fsdp'],
    ['Yurisaki', 16031, 100.9868, 2522, 'ap', 'fsd'],
    ['星海拾光', 15820, 100.9736, 2512, 'ap', 'fsp'],
    ['STAR☆RiN', 15624, 100.9705, 2498, 'fcp', 'fs'],
    ['QUERA', 15596, 100.9473, 2523, 'ap', ''],
    ['SOMAKU', 15302, 100.9279, 2431, 'fc', 'sync'],
    ['今天也在努力练习星星滑条的魔理沙', 14963, 100.8147, 2472, 'fc', ''],
    ['わたあめ', 14792, 100.7078, 2348, 'fc', 'fs'],
    ['THESKYYY', 14256, 100.6269, 2228, '', ''],
    ['Ocëan', 13892, 100.4517, 2398, 'fc', 'sync'],
    ['みかん', 14600, 100.4312, 2441, 'ap', ''],
    ['PON', 14132, 100.3862, 2351, '', ''],
    ['雾雨魔理沙', 14526, 100.3124, 2417, 'fc', 'fsp'],
    ['Kuro', 13760, 100.2152, 2395, 'fc', ''],
    ['Luna', 12980, 100.0131, 2295, '', ''],
]

export function groupRankDemo(mode: string): GroupRankPayload {
    const dx = mode === 'dx'
    const small = mode === 'small'
    const joined = mode !== 'unjoined'
    const song = dx
        ? {songId: 11663, title: '系ぎて', levelIndex: 4, ds: 15, version: 240, versionName: 'maimai でらっくす BUDDiES'}
        : small
            ? {songId: 11379, title: 'sølips', levelIndex: 2, ds: 13.7, version: 230, versionName: 'maimai でらっくす FESTiVAL'}
            : {songId: 227, title: 'Garakuta Doll Play', levelIndex: 3, ds: 14.2, version: 120, versionName: 'maimai GreeN'}
    const maxDxScore = dx ? 4104 : small ? 2175 : 2631
    const selfRank = dx ? 4 : small ? 2 : 13
    const pool = players.slice(0, dx ? 14 : small ? 3 : 15).map(([nickname, rating, ach, score, combo, fs], i) => {
        const achievement = dx ? [100.9612, 100.6715, 99.8243, 100.5015, 100.4273, 99.0215, 99.7412,
            98.8123, 97.6069, 99.4507, 100.0842, 98.3231, 99.9692, 99.7125][i]
            : small ? [100.9512, 100.2437, 98.8421][i] : ach
        const fc = dx ? ['ap', 'fcp', 'fc', 'fc', 'ap', '', 'fc', '', '', 'fc', 'fc', '', 'fcp', ''][i]
            : small ? ['ap', 'fc', ''][i] : combo
        const dxScore = Math.round(score * maxDxScore / 2631)
        return normalizeEntry({nickname, avatarUrl: demoAvatar(i), rating, achievement, dxScore, fc, fs}, i + 1, maxDxScore)
    })
    if (dx) pool.sort((a, b) => b.dxScore - a.dxScore)
    pool.forEach((entry, i) => {
        entry.rank = i + 1
        entry.isSelf = joined && entry.rank === selfRank
    })

    // 先用全群成绩汇总，再分页。AP 包含 AP+，FC 包含所有连击档位。
    const playedCount = pool.length
    const avgAchievement = pool.reduce((sum, e) => sum + e.achievement, 0) / playedCount
    const rankDist = {sssp: 0, sss: 0, ssp: 0, ss: 0, other: 0}
    const fcDist = {none: 0, fc: 0, fcp: 0, ap: 0, app: 0}
    for (const {rate, fc} of pool) {
        rankDist[rate in rankDist ? rate as keyof GroupRankDist : 'other']++
        fcDist[(fc || 'none') as keyof GroupFcDist]++
    }
    return normalizeGroupRank({
        ...song, chartType: dx || small ? 'DX' : 'SD', versionLogo: `/assets/maimai/version/Ver${song.version}.png`,
        sortMode: dx ? 'dx' : 'achievement', page: 1, pageSize: 10, totalRanked: playedCount,
        totalMembers: dx ? 19 : small ? 5 : 17, requesterJoined: joined,
        entries: pool.slice(0, 10), selfEntry: pool.slice(10).find(e => e.isSelf),
        stats: {
            playedCount, maxDxScore, rankDist, fcDist, avgAchievement,
            avgDxScore: pool.reduce((sum, e) => sum + e.dxScore, 0) / playedCount,
            stdDev: Math.sqrt(pool.reduce((sum, e) => sum + (e.achievement - avgAchievement) ** 2, 0) / playedCount),
        },
    })
}
