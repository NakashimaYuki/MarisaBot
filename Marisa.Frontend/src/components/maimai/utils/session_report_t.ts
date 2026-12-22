export interface SessionReportB50Entry {
    songId: number
    title: string
    levelIdx: number
    ds: number
    isNewEntry: boolean
    prevAch?: number | null
    currAch: number
    prevRa?: number | null
    currRa: number
    deltaRa: number
    fc: string
    fs: string
    dxStar: number
    isNewB15: boolean
    type?: string | null
    level?: string | null
}

export interface SessionReportHighlight {
    songId: number
    title: string
    levelIdx: number
    ds: number
    prevAch?: number | null
    currAch: number
    fc?: string
    fs?: string
    dxStar?: number
    badge: string
    badgeKind?: 'app' | 'ap' | 'fcp' | 'fc' | 'sssp' | 'sss' | 'dx' | 'pb' | string
}

export interface SessionReportClearedKadaiSong {
    songId: number
    title: string
    levelIdx: number
    ach: number
    fc?: string
    ds?: number
}

export interface SessionReportClearedKadai {
    kadaiTitle: string
    assignerName: string
    assignerQq: string | number
    clearedSongs: SessionReportClearedKadaiSong[]
}

export interface SessionReportData {
    // Player info
    nickname: string
    qq: string | number
    avatarUrl?: string | null
    source: string
    syncedAtText: string
    usedFallback?: boolean
    fallbackNotice?: string | null

    // Rating summary
    prevRating: number
    currRating: number
    deltaRating: number
    b35Rating: number
    b15Rating: number
    changedChartCount: number

    // Flags
    isBaseline: boolean
    isCircuitBroken: boolean
    circuitBreakReason?: string | null
    prevSyncedAtText?: string | null

    // Collapsible sections
    b50Entries: SessionReportB50Entry[]
    otherHighlights: SessionReportHighlight[]
    moreHighlightCount?: number
    clearedKadais: SessionReportClearedKadai[]
}

export function rankSlugOf(achievement: number): string {
    if (achievement >= 100.5) return 'sssp'
    if (achievement >= 100.0) return 'sss'
    if (achievement >= 99.5) return 'ssp'
    if (achievement >= 99.0) return 'ss'
    if (achievement >= 98.0) return 'sp'
    if (achievement >= 97.0) return 's'
    if (achievement >= 94.0) return 'aaa'
    if (achievement >= 90.0) return 'aa'
    if (achievement >= 80.0) return 'a'
    if (achievement >= 75.0) return 'bbb'
    if (achievement >= 70.0) return 'bb'
    if (achievement >= 60.0) return 'b'
    if (achievement >= 50.0) return 'c'
    return 'd'
}

export function normalizeFcSlug(fc: string | null | undefined): string {
    const v = (fc ?? '').trim().toLowerCase()
    return v === 'fc' || v === 'fcp' || v === 'ap' || v === 'app' ? v : ''
}

export function normalizeFsSlug(fs: string | null | undefined): string {
    const v = (fs ?? '').trim().toLowerCase()
    if (v === 'sync' || v === 'fs' || v === 'fsp' || v === 'fsd' || v === 'fsdp' || v === 'fdx' || v === 'fdxp') {
        return v
    }
    return ''
}

/**
 * 兼容后端 camelCase（主契约）与 PascalCase 键名，防止序列化策略差异导致白屏。
 */
export function normalizeSessionReport(raw: unknown): SessionReportData {
    const o = (raw ?? {}) as Record<string, unknown>
    const pick = <T>(camel: string, pascal: string, fallback: T): T => {
        if (o[camel] !== undefined) return o[camel] as T
        if (o[pascal] !== undefined) return o[pascal] as T
        return fallback
    }
    const pickFrom = <T>(obj: Record<string, unknown>, camel: string, pascal: string, fallback: T): T => {
        if (obj[camel] !== undefined) return obj[camel] as T
        if (obj[pascal] !== undefined) return obj[pascal] as T
        return fallback
    }

    const rawB50 = pick<unknown[]>('b50Entries', 'B50Entries', [])
    const b50Entries: SessionReportB50Entry[] = Array.isArray(rawB50)
        ? rawB50.map(item => {
            const e = (item ?? {}) as Record<string, unknown>
            return {
                songId: Number(pickFrom(e, 'songId', 'SongId', 0)),
                title: String(pickFrom(e, 'title', 'Title', '')),
                levelIdx: Number(pickFrom(e, 'levelIdx', 'LevelIdx', 3)),
                ds: Number(pickFrom(e, 'ds', 'Ds', 0)),
                isNewEntry: Boolean(pickFrom(e, 'isNewEntry', 'IsNewEntry', false)),
                prevAch: pickFrom<number | null | undefined>(e, 'prevAch', 'PrevAch', null),
                currAch: Number(pickFrom(e, 'currAch', 'CurrAch', 0)),
                prevRa: pickFrom<number | null | undefined>(e, 'prevRa', 'PrevRa', null),
                currRa: Number(pickFrom(e, 'currRa', 'CurrRa', 0)),
                deltaRa: Number(pickFrom(e, 'deltaRa', 'DeltaRa', 0)),
                fc: normalizeFcSlug(pickFrom<string>(e, 'fc', 'Fc', '')),
                fs: normalizeFsSlug(pickFrom<string>(e, 'fs', 'Fs', '')),
                dxStar: Number(pickFrom(e, 'dxStar', 'DxStar', 0)),
                isNewB15: Boolean(pickFrom(e, 'isNewB15', 'IsNewB15', false)),
                type: pickFrom<string | null | undefined>(e, 'type', 'Type', null),
                level: pickFrom<string | null | undefined>(e, 'level', 'Level', null),
            }
        })
        : []

    const rawHighlights = pick<unknown[]>('otherHighlights', 'OtherHighlights', [])
    const otherHighlights: SessionReportHighlight[] = Array.isArray(rawHighlights)
        ? rawHighlights.map(item => {
            const h = (item ?? {}) as Record<string, unknown>
            return {
                songId: Number(pickFrom(h, 'songId', 'SongId', 0)),
                title: String(pickFrom(h, 'title', 'Title', '')),
                levelIdx: Number(pickFrom(h, 'levelIdx', 'LevelIdx', 3)),
                ds: Number(pickFrom(h, 'ds', 'Ds', 0)),
                prevAch: pickFrom<number | null | undefined>(h, 'prevAch', 'PrevAch', null),
                currAch: Number(pickFrom(h, 'currAch', 'CurrAch', 0)),
                fc: normalizeFcSlug(pickFrom<string>(h, 'fc', 'Fc', '')),
                fs: normalizeFsSlug(pickFrom<string>(h, 'fs', 'Fs', '')),
                dxStar: Number(pickFrom(h, 'dxStar', 'DxStar', 0)),
                badge: String(pickFrom(h, 'badge', 'Badge', '突破')),
                badgeKind: pickFrom<string | undefined>(h, 'badgeKind', 'BadgeKind', undefined),
            }
        })
        : []

    const rawKadais = pick<unknown[]>('clearedKadais', 'ClearedKadais', [])
    const clearedKadais: SessionReportClearedKadai[] = Array.isArray(rawKadais)
        ? rawKadais.map(item => {
            const k = (item ?? {}) as Record<string, unknown>
            const rawSongs = pickFrom<unknown[]>(k, 'clearedSongs', 'ClearedSongs', [])
            return {
                kadaiTitle: String(pickFrom(k, 'kadaiTitle', 'KadaiTitle', '')),
                assignerName: String(pickFrom(k, 'assignerName', 'AssignerName', '')),
                assignerQq: pickFrom<string | number>(k, 'assignerQq', 'AssignerQq', ''),
                clearedSongs: Array.isArray(rawSongs)
                    ? rawSongs.map(song => {
                        const s = (song ?? {}) as Record<string, unknown>
                        return {
                            songId: Number(pickFrom(s, 'songId', 'SongId', 0)),
                            title: String(pickFrom(s, 'title', 'Title', '')),
                            levelIdx: Number(pickFrom(s, 'levelIdx', 'LevelIdx', 3)),
                            ach: Number(pickFrom(s, 'ach', 'Ach', 0)),
                            fc: normalizeFcSlug(pickFrom<string>(s, 'fc', 'Fc', '')),
                            ds: pickFrom<number | undefined>(s, 'ds', 'Ds', undefined),
                        }
                    })
                    : [],
            }
        })
        : []

    const prevRating = Number(pick('prevRating', 'PrevRating', 0))
    const currRating = Number(pick('currRating', 'CurrRating', 0))
    const deltaRating = Number(pick('deltaRating', 'DeltaRating', currRating - prevRating))

    return {
        nickname: String(pick('nickname', 'Nickname', 'PLAYER')),
        qq: pick<string | number>('qq', 'Qq', ''),
        avatarUrl: pick<string | null | undefined>('avatarUrl', 'AvatarUrl', null),
        source: String(pick('source', 'Source', '水鱼')),
        syncedAtText: String(pick('syncedAtText', 'SyncedAtText', '')),
        usedFallback: Boolean(pick('usedFallback', 'UsedFallback', false)),
        fallbackNotice: pick<string | null | undefined>('fallbackNotice', 'FallbackNotice', null),
        prevRating,
        currRating,
        deltaRating,
        b35Rating: Number(pick('b35Rating', 'B35Rating', 0)),
        b15Rating: Number(pick('b15Rating', 'B15Rating', 0)),
        changedChartCount: Number(pick('changedChartCount', 'ChangedChartCount', 0)),
        isBaseline: Boolean(pick('isBaseline', 'IsBaseline', false)),
        isCircuitBroken: Boolean(pick('isCircuitBroken', 'IsCircuitBroken', false)),
        circuitBreakReason: pick<string | null | undefined>('circuitBreakReason', 'CircuitBreakReason', null),
        prevSyncedAtText: pick<string | null | undefined>('prevSyncedAtText', 'PrevSyncedAtText', null),
        b50Entries,
        otherHighlights,
        moreHighlightCount: Number(pick('moreHighlightCount', 'MoreHighlightCount', 0)),
        clearedKadais,
    }
}

export const DEMO_SESSION_REPORT: SessionReportData = {
    nickname: 'MarisaDemo',
    qq: '10000001',
    avatarUrl: null,
    source: '水鱼',
    syncedAtText: '2026-12-17 19:20',
    usedFallback: false,
    fallbackNotice: null,
    prevRating: 16124,
    currRating: 16158,
    deltaRating: 34,
    b35Rating: 11328,
    b15Rating: 4830,
    changedChartCount: 14,
    isBaseline: false,
    isCircuitBroken: false,
    circuitBreakReason: null,
    prevSyncedAtText: '12-14 21:05',
    b50Entries: [
        {
            songId: 11805,
            title: '系ぎて',
            levelIdx: 3,
            ds: 14.6,
            isNewEntry: true,
            prevAch: null,
            currAch: 100.5421,
            prevRa: null,
            currRa: 328,
            deltaRa: 14,
            fc: 'fc',
            fs: '',
            dxStar: 3,
            isNewB15: true,
        },
        {
            songId: 11799,
            title: 'PANDORA PARADOXXX',
            levelIdx: 3,
            ds: 14.5,
            isNewEntry: false,
            prevAch: 99.8412,
            currAch: 100.5180,
            prevRa: 312,
            currRa: 326,
            deltaRa: 14,
            fc: 'ap',
            fs: 'fs',
            dxStar: 4,
            isNewB15: false,
        },
        {
            songId: 11746,
            title: 'Λzure Vixen',
            levelIdx: 3,
            ds: 14.4,
            isNewEntry: false,
            prevAch: 100.2850,
            currAch: 100.6845,
            prevRa: 317,
            currRa: 324,
            deltaRa: 7,
            fc: 'fcp',
            fs: 'fsd',
            dxStar: 4,
            isNewB15: true,
        },
        {
            songId: 11663,
            title: 'Solips',
            levelIdx: 4,
            ds: 14.7,
            isNewEntry: true,
            prevAch: null,
            currAch: 100.1290,
            prevRa: null,
            currRa: 319,
            deltaRa: 6,
            fc: '',
            fs: '',
            dxStar: 2,
            isNewB15: false,
        },
    ],
    otherHighlights: [
        {
            songId: 834,
            title: 'U&iVERSE -銀河商店街-',
            levelIdx: 3,
            ds: 13.7,
            prevAch: 100.7810,
            currAch: 101.0000,
            fc: 'app',
            fs: 'fsdp',
            dxStar: 5,
            badge: 'NEW AP+',
            badgeKind: 'app',
        },
        {
            songId: 11526,
            title: 'Transcend Lights',
            levelIdx: 3,
            ds: 13.4,
            prevAch: 100.4120,
            currAch: 100.8920,
            fc: 'ap',
            fs: 'fsp',
            dxStar: 4,
            badge: 'NEW AP',
            badgeKind: 'ap',
        },
        {
            songId: 11462,
            title: 'Latent Kingdom',
            levelIdx: 3,
            ds: 13.9,
            prevAch: 99.7105,
            currAch: 100.5312,
            fc: 'fc',
            fs: '',
            dxStar: 3,
            badge: 'NEW SSS+',
            badgeKind: 'sssp',
        },
        {
            songId: 11106,
            title: 'enchanted wanderer',
            levelIdx: 3,
            ds: 13.2,
            prevAch: 99.3200,
            currAch: 100.1840,
            fc: 'fcp',
            fs: 'sync',
            dxStar: 3,
            badge: 'NEW SSS',
            badgeKind: 'sss',
        },
    ],
    moreHighlightCount: 6,
    clearedKadais: [
        {
            kadaiTitle: 'SSS+ 进阶课题',
            assignerName: 'Alice',
            assignerQq: '10000002',
            clearedSongs: [
                {songId: 11746, title: 'Λzure Vixen', levelIdx: 3, ach: 100.6845, fc: 'fcp', ds: 14.4},
                {songId: 11462, title: 'Latent Kingdom', levelIdx: 3, ach: 100.5312, fc: 'fc', ds: 13.9},
            ],
        },
    ],
}

export const DEMO_SESSION_REPORT_CIRCUIT: SessionReportData = {
    nickname: 'MarisaDemo',
    qq: '10000001',
    avatarUrl: null,
    source: '落雪',
    syncedAtText: '2026-12-17 19:20',
    usedFallback: true,
    fallbackNotice: '水鱼查分器暂时超时，本次成绩已由落雪自动兜底（未覆盖本地基线快照）',
    prevRating: 15810,
    currRating: 16158,
    deltaRating: 348,
    b35Rating: 11328,
    b15Rating: 4830,
    changedChartCount: 47,
    isBaseline: false,
    isCircuitBroken: true,
    circuitBreakReason: '距上次同步已超过 14 天且本次变动达 47 首，已自动折叠为回归汇总',
    prevSyncedAtText: '11-26 18:40',
    b50Entries: [],
    otherHighlights: [],
    moreHighlightCount: 0,
    clearedKadais: [],
}

export const DEMO_SESSION_REPORT_BASELINE: SessionReportData = {
    nickname: 'MarisaDemo',
    qq: '10000001',
    avatarUrl: null,
    source: '水鱼',
    syncedAtText: '2026-12-17 19:20',
    usedFallback: false,
    fallbackNotice: null,
    prevRating: 16158,
    currRating: 16158,
    deltaRating: 0,
    b35Rating: 11328,
    b15Rating: 4830,
    changedChartCount: 0,
    isBaseline: true,
    isCircuitBroken: false,
    circuitBreakReason: null,
    prevSyncedAtText: null,
    b50Entries: [],
    otherHighlights: [],
    moreHighlightCount: 0,
    clearedKadais: [],
}

export const DEMO_SESSION_REPORT_EMPTY: SessionReportData = {
    nickname: 'MarisaDemo',
    qq: '10000001',
    avatarUrl: null,
    source: '水鱼',
    syncedAtText: '2026-12-17 19:20',
    usedFallback: false,
    fallbackNotice: null,
    prevRating: 16158,
    currRating: 16158,
    deltaRating: 0,
    b35Rating: 11328,
    b15Rating: 4830,
    changedChartCount: 2,
    isBaseline: false,
    isCircuitBroken: false,
    circuitBreakReason: null,
    prevSyncedAtText: '12-17 16:15',
    b50Entries: [],
    otherHighlights: [],
    moreHighlightCount: 0,
    clearedKadais: [],
}
