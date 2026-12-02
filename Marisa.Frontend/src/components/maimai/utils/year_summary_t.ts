export const YEAR_SUMMARY_START_DATE = '2026-06-11'
export const YEAR_SUMMARY_END_DATE = '2026-12-11'
export const YEAR_SUMMARY_MONTHS = 6
export const DEFAULT_HERO_FRAME_ID = 550307

export interface YearSummaryHeroPreset {
    frameId: number
    label: string
}

export const DEFAULT_HERO_PRESETS: YearSummaryHeroPreset[] = [
    {frameId: 550307, label: 'KALEIDXSCOPE -Ref:rain-'},
    {frameId: 550401, label: 'プリズムちほー2'},
    {frameId: 550306, label: 'KALEIDXSCOPE -PRiSM-'},
    {frameId: 550305, label: 'KALEIDXSCOPE -プリズム-'},
]

export interface YearSummaryPlayerProfile {
    nickname: string
    source: 'lxns' | 'divingfish' | 'manual'
    currentRating: number
    iconId?: number | null
    namePlateId?: number | null
    frameId?: number | null
    trophyName: string
    trophyColor: 'Normal' | 'Bronze' | 'Silver' | 'Gold' | 'Rainbow'
    courseRank?: number | null
    classRank?: number | null
    star?: number | null
}

export interface YearSummaryTrendPoint {
    date: string
    rating: number
}

export interface YearSummaryTimeline {
    startDate: string
    endDate: string
    playCount?: number | null
    startRating?: number | null
    startRatingDate: string
    endRating?: number | null
    endRatingDate: string
    trendPoints: YearSummaryTrendPoint[]
}

export interface YearSummaryHighlightSong {
    songId: number
    title: string
    type: 'DX' | 'SD'
    levelIndex: number
    level: string
    constant: number
    achievement: number
    rank: string
    rating: number
    dxScore: number
    maxDx: number
    fc: string
    fs: string
    tag: string
    playCount?: number | null
}

export interface YearSummaryPlateTotals {
    kiwami: number
    kiwamiTotal: number
    shou: number
    shouTotal: number
    kami: number
    kamiTotal: number
    maimai: number
    maimaiTotal: number
    hasha: boolean
}

export interface YearSummaryWishlistSong {
    songId: number
    title: string
    type: 'DX' | 'SD'
    levelIndex: number
    level: string
    constant: number
    coverUrl: string
    version: string
}

export interface YearSummaryWishlistArea {
    id: number
    name: string
    jpName?: string
    iconUrl?: string
}

export interface YearSummaryWishlistTrophy {
    id: number
    name: string
    color: 'Normal' | 'Bronze' | 'Silver' | 'Gold' | 'Rainbow'
    description?: string
}

export interface YearSummaryWishlistAsset {
    id: number
    name: string
    imageUrl: string
}

export interface YearSummaryWishlist {
    songs: YearSummaryWishlistSong[]
    areas: YearSummaryWishlistArea[]
    trophy?: YearSummaryWishlistTrophy | null
    frame?: YearSummaryWishlistAsset | null
    icon?: YearSummaryWishlistAsset | null
    message: string
    targetRating?: number | null
    targetPlates: string[]
}

export interface YearSummaryDraft {
    heroFrameId: number
    player: YearSummaryPlayerProfile
    timeline: YearSummaryTimeline
    highlightSongs: (YearSummaryHighlightSong | null)[]
    achievedPlates: string[]
    plateTotals?: YearSummaryPlateTotals | null
    wishlist: YearSummaryWishlist
}

export interface YearSummaryPlateCatalogItem {
    key: string
    kanji: string
    tier: string
    image: string
    sortOrder: number
    unlocked: boolean
    isNextVersion?: boolean
}

export interface YearSummaryScoreOption {
    songId: number
    title: string
    type: 'DX' | 'SD'
    levelIndex: number
    level: string
    constant: number
    achievement: number
    rank: string
    rating: number
    dxScore: number
    maxDx: number
    fc: string
    fs: string
}

export interface YearSummarySessionPayload {
    token: string
    hasSavedDraft: boolean
    draft: YearSummaryDraft
    playerScores: YearSummaryScoreOption[]
    allPlates: YearSummaryPlateCatalogItem[]
    heroPresets: YearSummaryHeroPreset[]
}

export interface CircleCatalogChart {
    levelIndex: number
    level: string
    constant: number
}

export interface CircleCatalogSong {
    id: number
    title: string
    artist: string
    type: 'DX' | 'SD'
    version: string
    cover: string
    charts: CircleCatalogChart[]
}

export interface CnSongSearchItem {
    id: number
    title: string
    type: 'DX' | 'SD'
    version: string
    levels: string[]
    constants: number[]
    maxDxList: number[]
}

export interface YearSummaryCatalogPayload {
    hasLocalCircleCatalog: boolean
    circleSongs: CircleCatalogSong[]
    circleAreas: YearSummaryWishlistArea[]
    trophies: YearSummaryWishlistTrophy[]
    frames: YearSummaryWishlistAsset[]
    icons: YearSummaryWishlistAsset[]
    allPlates: YearSummaryPlateCatalogItem[]
    cnSongs: CnSongSearchItem[]
    heroPresets: YearSummaryHeroPreset[]
}

export type EditorSectionKey = 'profile' | 'timeline' | 'highlights' | 'plates' | 'wishlist'

export const DIFF_NAMES = ['BASIC', 'ADVANCED', 'EXPERT', 'MASTER', 'Re:MASTER'] as const
export const DIFF_NAMES_ZH = ['绿谱', '黄谱', '红谱', '紫谱', '白谱'] as const
export const DIFF_COLORS = ['#22B84A', '#E8920C', '#E84358', '#9644DC', '#B479EA'] as const

const PLATE_KIWAMI_MAP: Record<string, number> = {
    '超': 6104, '檄': 6108, '橙': 6112, '晓': 6116, '桃': 6120, '樱': 6124,
    '紫': 6128, '堇': 6132, '白': 6136, '雪': 6140, '辉': 6144, '舞': 6149,
    '熊': 55101, '华': 109101, '爽': 159101, '煌': 209101, '宙': 259101,
    '星': 309101, '祭': 359101, '祝': 409101, '双': 459101, '宴': 509101,
    '镜': 559101, '彩': 609101, '廻': 709101,
}

export function resolvePlateImage(key: string, catalog?: YearSummaryPlateCatalogItem[]): string {
    const found = catalog?.find(p => p.key === key)
    if (found?.image) return found.image
    if (key === '霸者') return '/assets/maimai/pic/plate/UI_Plate_006148.png'

    const tierOffset: Record<string, number> = {'极': 0, '将': 1, '神': 2, '舞舞': 3}
    const tier = key.endsWith('舞舞') ? '舞舞' : key.slice(-1)
    const kanji = key.slice(0, key.length - tier.length)
    const offset = tierOffset[tier]
    if (offset === undefined) return ''

    if (kanji === '真') {
        const shinId = offset === 0 ? 6101 : offset === 2 ? 6102 : offset === 3 ? 6103 : 0
        return shinId ? `/assets/maimai/pic/plate/UI_Plate_${String(shinId).padStart(6, '0')}.png` : ''
    }

    if (kanji === '丸') {
        return `/assets/maimai/summary2026/plates/UI_Plate_${String(659101 + offset).padStart(6, '0')}.png`
    }

    const base = PLATE_KIWAMI_MAP[kanji]
    if (!base) return ''
    return `/assets/maimai/pic/plate/UI_Plate_${String(base + offset).padStart(6, '0')}.png`
}

export function resolvePlateTier(key: string): string {
    if (key === '霸者') return '霸者'
    if (key.endsWith('舞舞')) return '舞舞'
    return key.slice(-1)
}

export function buildStaticPlateCatalog(): YearSummaryPlateCatalogItem[] {
    const kanjis = ['彩', '镜', '宴', '双', '祝', '祭', '星', '宙', '煌', '爽', '华', '熊', '舞', '辉', '雪', '白', '堇', '紫', '樱', '桃', '晓', '橙', '檄', '超', '真']
    const tiers = ['舞舞', '神', '将', '极']
    const items: YearSummaryPlateCatalogItem[] = []
    let order = 0
    for (const tier of tiers) {
        for (const kanji of kanjis) {
            if (kanji === '真' && tier === '将') continue
            const key = kanji + tier
            const image = resolvePlateImage(key)
            if (image) {
                items.push({key, kanji, tier, image, sortOrder: order++, unlocked: false})
            }
        }
    }
    items.push({
        key: '霸者',
        kanji: '霸者',
        tier: '霸者',
        image: '/assets/maimai/pic/plate/UI_Plate_006148.png',
        sortOrder: order++,
        unlocked: false,
    })
    return items
}

export function ratingTier(ra: number): string {
    const steps = [1000, 2000, 4000, 7000, 10000, 12000, 13000, 14000, 14500, 15000, 16000]
    return String(steps.filter(x => ra >= x).length + 1).padStart(2, '0')
}

export function ratingStars(ra: number): number {
    if (ra < 14000) return 0
    const base = [16000, 15000, 14500, 14000].find(x => ra >= x)!
    return Math.min(Math.floor((ra - base) / 250) + 1, ra >= 15000 ? 4 : 2)
}

export function calcRank(ach: number): string {
    if (ach >= 100.5) return 'sssp'
    if (ach >= 100.0) return 'sss'
    if (ach >= 99.5) return 'ssp'
    if (ach >= 99.0) return 'ss'
    if (ach >= 98.0) return 'sp'
    if (ach >= 97.0) return 's'
    if (ach >= 94.0) return 'aaa'
    if (ach >= 90.0) return 'aa'
    if (ach >= 80.0) return 'a'
    if (ach >= 75.0) return 'bbb'
    if (ach >= 70.0) return 'bb'
    if (ach >= 60.0) return 'b'
    if (ach >= 50.0) return 'c'
    return 'd'
}

export function calcRa(ach: number, constant: number): number {
    const clamped = Math.min(Math.max(ach, 0), 100.5)
    let factor = 0
    if (clamped >= 100.5) factor = 22.4
    else if (clamped >= 100.4999) factor = 22.2
    else if (clamped >= 100.0) factor = 21.6
    else if (clamped >= 99.9999) factor = 21.4
    else if (clamped >= 99.5) factor = 21.1
    else if (clamped >= 99.0) factor = 20.8
    else if (clamped >= 98.9999) factor = 20.6
    else if (clamped >= 98.0) factor = 20.3
    else if (clamped >= 97.0) factor = 20.0
    else if (clamped >= 96.9999) factor = 17.6
    else if (clamped >= 94.0) factor = 16.8
    else if (clamped >= 90.0) factor = 15.2
    else if (clamped >= 80.0) factor = 13.6
    else if (clamped >= 79.9999) factor = 12.8
    else if (clamped >= 75.0) factor = 12.0
    else if (clamped >= 70.0) factor = 11.2
    else if (clamped >= 60.0) factor = 9.6
    else if (clamped >= 50.0) factor = 8.0
    else if (clamped >= 40.0) factor = 6.4
    else if (clamped >= 30.0) factor = 4.8
    else if (clamped >= 20.0) factor = 3.2
    else if (clamped >= 10.0) factor = 1.6
    return Math.floor(constant * clamped * factor / 100)
}

export function lxnsAssetSources(kind: 'icon' | 'plate' | 'frame' | 'jacket', id?: number | null): string[] {
    if (!id || id <= 0) return []
    return [
        `/Api/MaiMaiYearSummary/Asset?kind=${kind}&id=${id}`,
        `https://assets2.lxns.net/maimai/${kind}/${id}.png`,
    ]
}

export function danBadgePath(courseRank?: number | null): string {
    if (!courseRank || courseRank <= 0 || courseRank > 23) return ''
    if (courseRank === 11) return ''
    return `/assets/maimai/dan/UI_DNM_DaniTitle_${String(courseRank).padStart(2, '0')}.png`
}

export function trophyFramePath(color?: string): string {
    const safe = ['Normal', 'Bronze', 'Silver', 'Gold', 'Rainbow'].includes(color ?? '') ? color : 'Normal'
    return `/assets/maimai/pic/shougou/UI_CMN_Shougou_${safe}.png`
}

export function createEmptyDraft(): YearSummaryDraft {
    return {
        heroFrameId: DEFAULT_HERO_FRAME_ID,
        player: {
            nickname: '',
            source: 'manual',
            currentRating: 0,
            iconId: null,
            namePlateId: null,
            frameId: null,
            trophyName: '',
            trophyColor: 'Normal',
            courseRank: null,
            classRank: null,
            star: null,
        },
        timeline: {
            startDate: YEAR_SUMMARY_START_DATE,
            endDate: YEAR_SUMMARY_END_DATE,
            playCount: null,
            startRating: null,
            startRatingDate: '',
            endRating: null,
            endRatingDate: '',
            trendPoints: [],
        },
        highlightSongs: [],
        achievedPlates: [],
        plateTotals: null,
        wishlist: {
            songs: [],
            areas: [],
            trophy: null,
            frame: null,
            icon: null,
            message: '',
            targetRating: null,
            targetPlates: [],
        },
    }
}

export function createDemoDraft(): YearSummaryDraft {
    return {
        heroFrameId: 550307,
        player: {
            nickname: '示例玩家',
            source: 'lxns',
            currentRating: 16367,
            iconId: 550101,
            namePlateId: 409102,
            frameId: 550307,
            trophyName: 'Set sail for the Heaven',
            trophyColor: 'Rainbow',
            courseRank: 20,
            classRank: 15,
            star: 420,
        },
        timeline: {
            startDate: YEAR_SUMMARY_START_DATE,
            endDate: YEAR_SUMMARY_END_DATE,
            playCount: 808,
            startRating: 16234,
            startRatingDate: '2026-06-16',
            endRating: 16367,
            endRatingDate: '2026-11-27',
            trendPoints: [
                {date: '2026-06-16', rating: 16234},
                {date: '2026-07-04', rating: 16258},
                {date: '2026-07-22', rating: 16271},
                {date: '2026-08-12', rating: 16295},
                {date: '2026-09-03', rating: 16310},
                {date: '2026-09-25', rating: 16328},
                {date: '2026-10-18', rating: 16342},
                {date: '2026-11-09', rating: 16359},
                {date: '2026-11-27', rating: 16367},
            ],
        },
        highlightSongs: [
            {
                songId: 571,
                title: 'Our Wrenally',
                type: 'SD',
                levelIndex: 3,
                level: '14+',
                constant: 14.8,
                achievement: 100.5263,
                rank: 'sssp',
                rating: 333,
                dxScore: 2671,
                maxDx: 2997,
                fc: 'fc',
                fs: 'fs',
                tag: '本版本最满意的鸟加',
                playCount: 61,
            },
            {
                songId: 11662,
                title: 'raputa',
                type: 'DX',
                levelIndex: 3,
                level: '14+',
                constant: 14.9,
                achievement: 100.5098,
                rank: 'sssp',
                rating: 335,
                dxScore: 2810,
                maxDx: 3132,
                fc: 'fcp',
                fs: 'fsd',
                tag: '年度最爱神曲神谱',
                playCount: 46,
            },
            {
                songId: 11223,
                title: 'Heavenly Blast',
                type: 'DX',
                levelIndex: 3,
                level: '14+',
                constant: 14.8,
                achievement: 100.5932,
                rank: 'sssp',
                rating: 333,
                dxScore: 2122,
                maxDx: 2507,
                fc: 'fc',
                fs: 'fs',
                tag: '后半段硬抗过去',
                playCount: 54,
            },
            {
                songId: 11686,
                title: 'Λzure Vixen',
                type: 'DX',
                levelIndex: 3,
                level: '14+',
                constant: 14.6,
                achievement: 100.6409,
                rank: 'sssp',
                rating: 328,
                dxScore: 2905,
                maxDx: 3309,
                fc: 'ap',
                fs: 'fsd',
                tag: '手感爆棚直接鸟加',
                playCount: 28,
            },
        ],
        achievedPlates: ['彩极', '祝将', '祭将', '祝极', '祭极', '煌将', '爽将', '华将', '樱将', '白将'],
        plateTotals: {
            kiwami: 2,
            kiwamiTotal: 25,
            shou: 12,
            shouTotal: 24,
            kami: 0,
            kamiTotal: 25,
            maimai: 0,
            maimaiTotal: 25,
            hasha: false,
        },
        wishlist: {
            songs: [
                {
                    songId: 11905,
                    title: 'Daredevil Glaive',
                    type: 'DX',
                    levelIndex: 3,
                    level: '14',
                    constant: 14.2,
                    coverUrl: '/assets/maimai/summary2026/covers/11905.jpg',
                    version: 'CiRCLE',
                },
                {
                    songId: 11889,
                    title: 'Get U ♭ack',
                    type: 'DX',
                    levelIndex: 3,
                    level: '14+',
                    constant: 14.6,
                    coverUrl: '/assets/maimai/summary2026/covers/11889.jpg',
                    version: 'CiRCLE',
                },
                {
                    songId: 11906,
                    title: 'Unwelcome School',
                    type: 'DX',
                    levelIndex: 4,
                    level: '14',
                    constant: 14.1,
                    coverUrl: '/assets/maimai/summary2026/covers/11906.jpg',
                    version: 'CiRCLE',
                },
            ],
            areas: [
                {id: 600051, name: '蔚蓝档案区域', jpName: 'ブルーアーカイブちほー', iconUrl: '/assets/maimai/summary2026/areas/600051.png'},
                {id: 600003, name: '高天原区域2', jpName: '高天原ちほー2', iconUrl: '/assets/maimai/summary2026/areas/600003.png'},
                {id: 600002, name: '可爱区域2', jpName: 'kawaiiちほー2', iconUrl: '/assets/maimai/summary2026/areas/600002.png'},
            ],
            trophy: {id: 600012, name: 'One for all, All for one', color: 'Rainbow'},
            frame: {id: 600301, name: '高天原ちほー2', imageUrl: '/assets/maimai/summary2026/frames/600301.jpg'},
            icon: {id: 600304, name: 'メノウ', imageUrl: '/assets/maimai/summary2026/icons/600304.png'},
            message: '希望新版本少一些破防，更多地享受音乐与拼机的快乐，感谢一路相伴的朋友们，舞萌 DX2027 继续并肩前行。',
            targetRating: 16450,
            targetPlates: ['彩舞舞', '星舞舞', '祝舞舞'],
        },
    }
}
