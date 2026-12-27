(() => {
    'use strict';
    if (window.__tasiaLibraryGroups) return;
    window.__tasiaLibraryGroups = '1.0.1';
    const style = document.createElement('style');
    style.textContent = `
    .tg-replaced, .emby-scrollbuttons:has(~ .tg-shelf), .MuiStack-root > .tg-hidden-link { display:none!important }
    .tg-nav { display:flex; align-items:center; max-width:24vw; overflow-x:auto; scrollbar-width:thin }
    .tg-nav button { cursor:pointer; padding:.5em .65em; color:inherit; font:inherit; font-size:.91em; white-space:nowrap; border:0; border-radius:.45em; background:transparent }
    .tg-nav button:hover,.tg-nav button:focus-visible { background:#ffffff22 }
    .tg-shelf { scroll-margin-top:7em; padding-block: .6em 1.1em; }
    .tg-shelf button { font:inherit; color:inherit; border:0; cursor:pointer; }
    .tg-shelf .tg-trail { display:flex; flex-wrap:wrap; align-items:center; gap:.3em; margin-bottom:.75em }
    .tg-shelf .tg-trail button { padding:.45em .7em; border-radius:.6em; background:#83859d26 }
    .tg-shelf .tg-grid { display:grid; grid-template-columns:repeat(auto-fill,minmax(min(100%,15em),1fr)); gap:1em }
    .tg-shelf .tg-card { position:relative; isolation:isolate; display:flex; flex-direction:column; text-align:left; justify-content:space-between;
        overflow:hidden; min-height:9.25em; padding:1.15em; border-radius:.9em; color:white; background:linear-gradient(125deg,var(--tone),#101726);
        box-shadow:inset 0 0 0 1px #ffffff24; transition:transform .15s ease }
    .tg-shelf .tg-card::before { content:""; position:absolute; inset:0; z-index:-1;
        background:linear-gradient(0deg,#070e20c9,transparent 90%),radial-gradient(circle at 100% 0%,#ffffff31,transparent 62%) }
    .tg-shelf .tg-card::after { content:""; position:absolute; z-index:-2; right:-3em; top:-5em; border:1px solid #ffffff20;
        width:12em;height:12em;border-radius:44%;box-shadow:0 0 0 1em #ffffff0c,0 0 0 2em #ffffff0b,0 0 0 3em #ffffff09;transform:rotate(25deg) }
    .tg-shelf .tg-icon { font-size:1.45em; line-height:1.1 }
    .tg-shelf .tg-card b { margin-top:.8em; font-size:1.24em; line-height:1.18; overflow-wrap:anywhere; letter-spacing:-.02em }
    .tg-shelf .tg-card small { margin-top:.4em; color:#e5e9f8; font-size:.84em }
    .tg-shelf .tg-card img { position:absolute; z-index:-2; inset:0; width:100%;height:100%;object-fit:cover }
    .tg-shelf button:focus-visible,.tg-shelf button:hover { outline:.16em solid #91dafe;outline-offset:2px }
    @media(prefers-reduced-motion:no-preference){.tg-shelf .tg-card:hover{transform:translateY(-2px)}}
    @media(max-width:600px){.tg-shelf .tg-grid{grid-template-columns:repeat(2,minmax(0,1fr));gap:.75em}.tg-shelf .tg-card{font-size:.86em;min-height:8.6em;padding:.9em}}
    `;
    document.head.append(style);
    const key = id => (id || '').replaceAll('-', '').toLowerCase();
    const make = (tag, cls, label) => {
        const node = document.createElement(tag);
        node.className = cls;
        if (label != null) node.textContent = label;
        return node;
    };
    let active, request, pending, sequence = 0;
    function clear() {
        sequence++;
        request?.abort();
        pending = null;
        if (!active) return;
        active.nav?.remove();
        for (const link of active.hidden) link.classList.remove('tg-hidden-link');
        active.native.classList.remove('tg-replaced');
        active.shelf.remove();
        active = null;
    }
    function linkId(link) {
        const match = link?.getAttribute('href')?.match(/[?&](?:topParentId|parentId|id)=([0-9a-f-]+)/i);
        return key(match?.[1]);
    }
    function toolbar() {
        const fav = document.querySelector('.MuiStack-root > a[href$="/home?tab=1"]');
        if (!fav || !active) return;
        const {assigned,roots,open,hidden,shelf} = active;
        for (const link of fav.parentElement.querySelectorAll(':scope > a:not([target])')) {
            if (assigned.has(linkId(link))) {
                link.classList.add('tg-hidden-link');
                hidden.add(link);
            } else link.classList.remove('tg-hidden-link');
        }
        if (active.nav?.parentElement === fav.parentElement) return;
        active.nav?.remove();
        const nav = make('div','tg-nav');
        for (const group of roots) {
            const b = make('button','',(group.icon || '▤') + ' ' + group.name);
            b.type = 'button';
            b.onclick = () => {
                open(group,true);
                shelf.scrollIntoView({block:'nearest'});
            };
            nav.append(b);
        }
        fav.after(nav);
        active.nav = nav;
    }
    function mount(native, items, groups, user) {
        const keep = new Set();
        const all = new Map(groups.map(g => [key(g.id),g]));
        for (const g of groups) {
            g.libraries = g.libraries.map(key).filter(id => items.has(id));
            if (!g.libraries.length) continue;
            for (let p = g; p && !keep.has(p); p = all.get(key(p.parentId))) keep.add(p);
        }
        groups = groups.filter(g => keep.has(g));
        if (!groups.length) return;
        const assigned = new Set(groups.flatMap(g => g.libraries));
        const other = [...items.keys()].filter(id => !assigned.has(id));
        const shelf = make('div','tg-shelf padded-left padded-right');
        let current;
        function render(group, focus) {
            current = group;
            shelf.replaceChildren();
            if (group) {
                const trail = make('div','tg-trail');
                const chain = [];
                for (let p = group; p; p = all.get(key(p.parentId))) chain.unshift(p);
                for (const p of [null,...chain]) {
                    const b = make('button','',p?.name || 'All groups');
                    b.type = 'button';
                    b.onclick = () => render(p,true);
                    if (p) trail.append('›');
                    trail.append(b);
                }
                shelf.append(trail);
            }
            const grid = make('div','tg-grid');
            shelf.append(grid);
            function card(name, icon, color, cover, subtitle, open) {
                const b = make('button','tg-card');
                b.type = 'button';
                b.style.setProperty('--tone',color);
                if (cover) {
                    const image = make('img','');
                    image.alt = '';
                    image.src = cover;
                    b.append(image);
                }
                const body = make('div','');
                body.append(make('b','',name),make('small','',subtitle));
                body.style.display = 'grid';
                b.append(make('span','tg-icon',icon),body);
                b.onclick = open;
                grid.append(b);
            }
            const children = groups.filter(g => key(g.parentId) === key(group?.id));
            for (const g of children) {
                const count = g.libraries.length + groups.filter(c => key(c.parentId) === key(g.id)).length;
                card(g.name,g.icon || '▤',g.color,g.cover,count + (count === 1 ? ' item' : ' items') + '  ›',() => render(g,true));
            }
            for (const id of group ? group.libraries : other) {
                const item = items.get(id);
                const type = item.node.dataset.collectiontype;
                const icon = type === 'movies' ? '🎬' : type === 'tvshows' ? '📺' : type === 'music' ? '♫' : '▥';
                card(item.title,icon,'#30567f',item.cover,'Open library  ›',() => item.link.click());
            }
            if (focus) grid.firstElementChild?.focus();
        }
        shelf.onkeydown = e => {
            if (e.key === 'Escape' && current) { e.preventDefault(); e.stopPropagation(); render(all.get(key(current.parentId)),true); }
        };
        render(null,false);
        native.before(shelf);
        native.classList.add('tg-replaced');
        active = {native,shelf,user,assigned,hidden:new Set(),roots:groups.filter(g=>!g.parentId),
            open:render,first:items.values().next().value.node,size:items.values().next().value.node.parentElement.childElementCount};
        toolbar();
    }
    function findRow() {
        for (const row of document.querySelectorAll('#homeTab .itemsContainer')) {
            if (row.querySelector(':scope > .card[data-type="CollectionFolder"],:scope > .card[data-type="UserView"],:scope > .homeLibraryButton')) return row;
        }
    }
    async function refresh() {
        if (!onHome()) { clear(); return; }
        const client = window.ApiClient;
        const user = key(client?.getCurrentUserId?.());
        const row = findRow();
        if (active && active.user === user && active.shelf.isConnected && row?.contains(active.first) && row.childElementCount === active.size) {
            toolbar();
            return;
        }
        if (pending && pending.row === row && pending.user === user) return;
        clear();
        if (!row || !user || !client?.accessToken?.()) return;
        const version = sequence;
        pending = {row,user};
        request = new AbortController();
        try {
            const url = new URL(client.getUrl('TasiaGroups/layout'), location.href);
            if (url.origin !== location.origin) return;
            const response = await fetch(url,{headers:{Accept:'application/json; profile="CamelCase"',Authorization:'MediaBrowser Token="' + client.accessToken() + '"'},signal:request.signal,cache:'no-store'});
            if (!response.ok) return;
            const data = await response.json();
            if (version !== sequence || !row.isConnected || key(data.userId) !== user || key(client.getCurrentUserId()) !== user || !data.groups?.length) return;
            const items = new Map();
            for (const node of row.children) {
                if (!node.matches('.card,.homeLibraryButton,[data-id]')) continue;
                const link = node.matches('a') ? node : node.querySelector('a.cardImageContainer[href],a[href],.cardImageContainer') || node;
                const id = key(node.dataset.id) || linkId(link) || 'unmapped-' + items.size;
                if (items.has(id)) continue;
                const title = link.getAttribute('aria-label') || node.querySelector('.homeLibraryText,.cardText')?.textContent.trim() || node.textContent.trim();
                const image = link.dataset.src || link.style.backgroundImage.match(/url\(["']?(.*?)["']?\)/)?.[1];
                let cover = null;
                if (image && URL.canParse?.(image,location.href) && new URL(image,location.href).origin === location.origin) cover = image;
                items.set(id,{node,link,title,cover});
            }
            const native = row.parentElement.matches('.emby-scroller,[is=emby-scroller]') ? row.parentElement : row;
            mount(native,items,data.groups,user);
        } catch { /* Leave Jellyfin's original row intact if the plugin is unavailable. */ }
        finally { if (sequence === version) pending = null; }
    }
    let timer;
    function onHome() {
        const [route,query] = location.hash.split('?');
        return /^(?:#\/?(?:home\/?)?)?$/i.test(route) && !Number(new URLSearchParams(query).get('tab'));
    }
    function queue() {
        if (!onHome()) { clearTimeout(timer); timer = null; clear(); return; }
        if (!timer) timer = setTimeout(() => { timer = null; refresh(); },100);
    }
    // React Router also changes pages via pushState, without a hashchange.
    const observer = new MutationObserver(records => {
        if (!onHome()) { if (active || pending) queue(); return; }
        if (active && !active.shelf.isConnected) { queue(); return; }
        for (const r of records) {
            if (r.target.matches?.('#homeTab .itemsContainer,.MuiStack-root')) { queue(); return; }
            for (const n of r.addedNodes) {
                if (n.nodeType !== 1) continue;
                const selectors = '#homeTab,.homeSectionsContainer,.itemsContainer,.homeLibraryButton,.card[data-type="CollectionFolder"],.card[data-type="UserView"],a[href$="/home?tab=1"]';
                if (n.matches(selectors) || n.querySelector(selectors)) { queue(); return; }
            }
        }
    });
    function watch() {
        observer.observe(document.body,{childList:true,subtree:true});
        queue();
    }
    window.addEventListener('hashchange',queue);
    window.addEventListener('popstate',queue);
    window.navigation?.addEventListener('currententrychange',queue);
    window.addEventListener('tasia-groups-changed',() => { clear(); queue(); });
    window.addEventListener('pageshow',watch);
    window.addEventListener('pagehide',() => { observer.disconnect(); clearTimeout(timer); timer=null; clear(); });
    document.addEventListener('viewshow',queue);
    watch();
})();
