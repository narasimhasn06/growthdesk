import { useEffect, useState } from 'react'

export type Theme = 'light' | 'dark' | 'system'
const media = window.matchMedia('(prefers-color-scheme: dark)')

function apply(theme: Theme) {
  const dark = theme === 'dark' || (theme === 'system' && media.matches)
  document.documentElement.classList.toggle('dark', dark)
}

export function useTheme() {
  const [theme, setTheme] = useState<Theme>(() => (localStorage.getItem('gd-theme') as Theme | null) ?? 'system')
  useEffect(() => {
    localStorage.setItem('gd-theme', theme)
    apply(theme)
    if (theme !== 'system') return
    const onChange = () => apply('system')
    media.addEventListener('change', onChange)
    return () => media.removeEventListener('change', onChange)
  }, [theme])
  return { theme, setTheme }
}