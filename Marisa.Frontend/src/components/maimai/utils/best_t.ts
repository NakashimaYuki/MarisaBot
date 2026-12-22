export interface TrueBreakMeta {
    top50_total: number;
    all_101_count: number;
    all_101_total: number;
}

export interface MaiMaiRating {
    additional_rating: number;
    charts: Charts;
    nickname: string;
    plate: string;
    rating: number;
    user_data: null;
    user_id: null;
    username: string;
    title?: string;
    merged?: boolean;
    theme?: string;
    mode?: 'best' | 'true_break';
    true_break_meta?: TrueBreakMeta;
}

export interface Charts {
    dx: Score[];
    sd: Score[];
}

export interface Score {
    achievements: number;
    ds: number;
    dxScore: number;
    max_dx: number;
    fc: string;
    fs: string;
    level: string;
    level_index: number;
    level_label: string;
    ra: number;
    rate: string;
    song_id: number;
    title: string;
    type: string;
    true_break_count?: number;
    is_fallback_total_break?: boolean;
}

export interface B50ThemeInfo {
    id: string;
    name: string;
    aliases: string[];
    dark: boolean;
    accent: string;
    isNew?: boolean;
}

/**
 * Canonical 26 B50 background themes matching `b50_themes.pcss` (`.theme-<id>`)
 * and backend `B50ThemeStore`.
 */
export const B50_THEMES: readonly B50ThemeInfo[] = [
    { id: 'circle',     name: 'CiRCLE',  aliases: ['圆环', '2027'], dark: false, accent: '#f93eac', isNew: true },
    { id: 'dots',       name: '波点',    aliases: [],               dark: false, accent: '#9c7ef5' },
    { id: 'rainbow',    name: '彩虹',    aliases: [],               dark: false, accent: '#ff6ca8' },
    { id: 'prism',      name: '棱镜',    aliases: [],               dark: false, accent: '#8a7bf5' },
    { id: 'holo',       name: '全息',    aliases: ['珠光'],         dark: false, accent: '#c78cff' },
    { id: 'candy',      name: '糖果',    aliases: ['条纹'],         dark: false, accent: '#ff82ba' },
    { id: 'sakura',     name: '樱花',    aliases: ['花瓣'],         dark: false, accent: '#ff77a9' },
    { id: 'matcha',     name: '抹茶',    aliases: ['绿茶'],         dark: false, accent: '#7ea846' },
    { id: 'lemon',      name: '柠檬',    aliases: ['苏打'],         dark: false, accent: '#e2bd1f' },
    { id: 'ocean',      name: '海洋',    aliases: ['深海'],         dark: false, accent: '#3d95dc' },
    { id: 'snow',       name: '初雪',    aliases: ['雪花'],         dark: false, accent: '#68a4e8' },
    { id: 'sunset',     name: '晚霞',    aliases: ['黄昏'],         dark: true,  accent: '#f28482' },
    { id: 'maple',      name: '红叶',    aliases: ['枫叶'],         dark: false, accent: '#e0603c' },
    { id: 'honey',      name: '蜂巢',    aliases: ['蜂蜜'],         dark: false, accent: '#e9a62a' },
    { id: 'watercolor', name: '水彩',    aliases: [],               dark: false, accent: '#82b9ff' },
    { id: 'plaid',      name: '格纹',    aliases: ['格子'],         dark: false, accent: '#c42834' },
    { id: 'night',      name: '星夜',    aliases: ['星空'],         dark: true,  accent: '#8f6cf0' },
    { id: 'aurora',     name: '极光',    aliases: [],               dark: true,  accent: '#42e8b8' },
    { id: 'cyber',      name: '赛博',    aliases: ['霓虹'],         dark: true,  accent: '#ff2ed6' },
    { id: 'vapor',      name: '蒸汽波',  aliases: ['落日'],         dark: true,  accent: '#ff70c8' },
    { id: 'gold',       name: '金箔',    aliases: ['黄金'],         dark: false, accent: '#e6b93a' },
    { id: 'seigaiha',   name: '青海波',  aliases: ['和风'],         dark: true,  accent: '#4e7dd0' },
    { id: 'bauhaus',    name: '包豪斯',  aliases: ['几何'],         dark: false, accent: '#e2453a' },
    { id: 'collage',    name: '拼贴',    aliases: ['曲绘'],         dark: false, accent: '#7c6cf0' },
    { id: 'claude',     name: 'Claude',  aliases: [],               dark: false, accent: '#c15f3c' },
    { id: 'chatgpt',    name: 'ChatGPT', aliases: [],               dark: false, accent: '#10a37f' },
] as const;

export const B50_THEME_IDS: readonly string[] = B50_THEMES.map(t => t.id);

export const B50_THEME_ID_SET = new Set<string>(B50_THEME_IDS);

export function normalizeB50Theme(theme?: string | null): string | null {
    if (!theme) return null;
    const key = theme.trim().toLowerCase();
    if (!key || key === 'random') return null;
    return B50_THEME_ID_SET.has(key) ? key : null;
}

export interface B50ThemeGalleryItem {
    id: string;
    name: string;
    aliases?: string[];
    isNew?: boolean;
}

export interface B50ThemeGalleryPayload {
    nickname?: string;
    current_theme?: string | null;
    currentTheme?: string | null;
    themes?: B50ThemeGalleryItem[];
    sample_covers?: number[];
}
