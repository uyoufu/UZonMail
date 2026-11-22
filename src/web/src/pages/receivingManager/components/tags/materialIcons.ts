import * as icons from '@quasar/extras/material-icons'

/** Icon paths from the installed Material Icons library. */
const iconPaths = new Map(Object.entries(icons))
export const materialIcons = [...iconPaths.keys()].filter(name => name.startsWith('mat'))
export function getMaterialIcon(name: string | undefined): string | undefined {
  return name ? iconPaths.get(name) : undefined
}
