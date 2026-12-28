Signing in to sp-mod lets the app act as you there: your downloads count on your sp-mod account, and you can endorse, react to, subscribe to and list mods without opening the site.

## Signing in
Press the person button at the top of the window, left of the **?**, or open **Options** and press **Sign in** on **sp-mod account**. sp-mod's own sign-in page opens in a window of its own; sign in by email or with Discord. The window closes once you're in, and the person button fills in.

Tick **Remember me** on that page to stay signed in. Without it you're signed out when the app closes, as in a browser. **Options**, **sp-mod account** says which one you have.

Signing in needs Microsoft's WebView2 Runtime, which Windows 10 and 11 normally have. The Edge browser itself isn't needed, and it works with Edge uninstalled. Without it, **Options** offers **Get WebView2**.

## What it changes
- **Downloads count.** Every download the app makes while you're signed in counts on your sp-mod account, so a mod's page shows the version you have and when you downloaded it, as it would after downloading from the site.
- **Endorse and react.** A 👍 button appears on [Browse](Browse) and [Installed](Installed) cards, addons' included, and in an addon's window. It opens a pop-up with the mod's card from sp-mod: **Subscribe**, **Endorse**, **Add to list** and its reactions (an addon has no **Subscribe**). The pop-up grows to fit the reactions picker. Press its **✕** or Esc, or click anywhere outside it, to close it; that click only closes it and doesn't press what's underneath. The 👍 is a field in [card layouts](Installed#card-layouts), so you can take it off the cards.
- **Endorse the app.** The 👍 at the top of the window, next to the Discord button, does the same for TCFModManager itself.
- **Comments.** The **Comments** tab in a mod's details uses the same sign-in.

Cards can also show a mod's endorsement and favourite counts; both are card layout fields too.

## Signing out
Press the person button and pick **Sign out**, or press **Sign out** in **Options**. It removes the sp-mod and Discord sign-in from this PC. It doesn't sign you out anywhere else. **Open my sp-mod account**, on the same menu, opens your account page in the app.

## Is it safe?
- You sign in on sp-mod's own page, over HTTPS. The window shows a padlock and the page's address.
- Your password goes to sp-mod, never to this app. The app doesn't see it or keep it, and password saving and autofill are off in the sign-in window.
- The sign-in window only goes to sp-mod and Discord. Any other link opens in your browser.
- What stays on your PC is sp-mod's sign-in cookie, in the app's `data\webView2\` folder. Windows encrypts it so that only your Windows account can read it.
