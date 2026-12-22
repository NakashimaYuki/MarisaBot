/** @type {import('tailwindcss').Config} */
module.exports = {
    darkMode: 'media',
    theme: {
        extend: {},
        fontFamily: {
            'osu-web': 'Torus,Inter,"Helvetica Neue",Tahoma,Arial,"Hiragino Kaku Gothic ProN",Meiryo,"Microsoft YaHei","Apple SD Gothic Neo",sans-serif'.split(','),
            'fangSong': 'Torus,FangSong'.split(','),
            'osu-rank': 'Venera',
            'console': 'Consolas,monospace',
            'wenkai': '"PingFang SC","Microsoft YaHei","Hiragino Sans GB","Noto Sans CJK SC",sans-serif'.split(','),
            'arial': 'Arial,sans-serif'.split(','),
        }
    },
    variants: {
        extend: {},
    },
    plugins: [],
    content: ['./public/**/*.html', './src/**/*.{vue,js,ts,jsx,tsx}'],
}
