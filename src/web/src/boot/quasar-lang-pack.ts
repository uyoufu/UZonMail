import { defineBoot } from '#q-app'
import { Lang } from 'quasar'
import { useSessionStorage } from '@vueuse/core'

// relative path to your node_modules/quasar/..
// change to YOUR path
const langList = import.meta.glob<Parameters<typeof Lang.set>[0]>('/node_modules/quasar/lang/*.js', {
  import: 'default'
})
// or just a select few (example below with only DE and FR):
// import.meta.glob('../../node_modules/quasar/lang/(de|fr).js')

export default defineBoot(async () => {
  const locale = useSessionStorage('locale', 'zh-CN').value
  try {
    const quasarLocale = langList[`/node_modules/quasar/lang/${locale}.js`]
    if (!quasarLocale) {
      throw new Error(`Quasar Language Pack ${locale} does not exist`)
    }
    Lang.set(await quasarLocale())

  } catch (err) {
    console.error(err)
    // Requested Quasar Language Pack does not exist,
    // let's not break the app, so catching error
  }
})
