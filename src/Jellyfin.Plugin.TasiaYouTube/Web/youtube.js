(() => {
    'use strict';
    if (window.tasiaOpenYouTube) return;
    const yt = 'https://www.youtube.com/';
    const videoId = /^[a-zA-Z0-9_-]{11}$/;
    const make = (tag,text,cls) => {
        const node=document.createElement(tag);
        if (text) node.textContent=text;
        if (cls) node.className=cls;
        return node;
    };
    const external=(name,url)=>{
        const link=make('a',name);
        link.href=url; link.target='_blank'; link.rel='noopener noreferrer';
        return link;
    };
    let dialog;
    window.tasiaOpenYouTube = (initial) => {
        const client=window.ApiClient;
        if (!client?.accessToken() || dialog?.open) return;
        const user=client.getCurrentUserId();
        const modal=dialog=make('dialog');
        modal.dataset.route=location.hash;
        modal.style.cssText='width:min(1200px,96vw);height:90dvh;padding:0;border:1px solid #444753;border-radius:20px;background:#101117;color:#fafafa;overflow:auto;margin:auto';
        const host=make('div');
        modal.append(host);
        const root=host.attachShadow({mode:'open'});
        root.innerHTML=`
<style>
*{box-sizing:border-box}main{font:16px/1.45 system-ui,sans-serif;padding:clamp(12px,3vw,32px)}
header,form,nav,footer,.line{display:flex;align-items:center;gap:10px;flex-wrap:wrap}
h1{font-size:1.55em;letter-spacing:-.04em;margin:0 auto 0 0}h1 span{background:#e32237;border-radius:9px;padding:2px 10px;font-size:.75em}
button,input,a{font:inherit;color:inherit;border:none;text-decoration:none}
button,a{background:#262935;border-radius:10px;padding:.55em .9em;cursor:pointer;font-size:.9em}
button:hover,a:hover,button[aria-pressed=true]{background:#43495d}button:focus-visible,a:focus-visible,input:focus-visible{outline:2px solid #84c4ff}
form{margin:22px 0 14px}input{flex:1;min-width:120px;padding:13px;border:1px solid #444753;background:#1a1b24;border-radius:12px}
form button{background:#c91b35;padding:14px 20px;font-weight:650}nav{gap:6px}nav button{border-radius:24px}
#msg{color:#c4c8d6;display:block;margin:18px 0;overflow-wrap:anywhere}
#results{display:grid;grid-template-columns:repeat(auto-fill,minmax(min(224px,100%),1fr));gap:20px 14px}
article{min-width:0}article>button:first-child,article>a{display:block;text-align:left;width:100%;padding:0 0 10px;overflow:hidden;background:transparent}
article b,article small{display:block;overflow-wrap:anywhere}article b{margin:9px 0 4px}small{color:#babfce}
img{width:100%;aspect-ratio:16/9;object-fit:cover;border-radius:12px;display:block;background:#252631}
article button:hover b{color:#9edaff}article button+button{padding:.35em .65em;margin-right:6px}
footer{justify-content:center;margin:18px 0}
iframe{width:100%;height:auto;min-height:200px;aspect-ratio:16/9;border:none;background:#000;margin-top:12px}
#player:not(:empty){margin:1em auto;max-width:920px}.line b{flex:1;overflow-wrap:anywhere}
#options{display:flex;gap:8px;align-items:center;flex-wrap:wrap;margin:12px 0}
@media(max-width:600px){main{font-size:14px}header h1{width:100%}form button{padding:10px}}
</style>
<main><header><h1><span>▶</span> YouTube</h1><button id="account" hidden>Connect YouTube</button><button id="close">Close ✕</button></header>
<form><input type="search" aria-label="Search YouTube" placeholder="Search YouTube or paste a video link" required maxlength="500"><button>Search</button></form>
<nav></nav><section id="player"></section><output role="status" id="msg"></output><div id="options"></div><section id="results"></section><footer></footer></main>`;
        const $=q=>root.querySelector(q);
        const msg=$('#msg'),input=$('input'),grid=$('#results'),options=$('#options'),player=$('#player');
        const lifetime=new AbortController();
        let canPublish=false;
        let generation=0, account={}, favorites=new Set(),current='search', searchTerm='', popup;
        function error(e){msg.textContent=e.message || 'Request failed.'}
        function button(label,fn){
            const b=make('button',label); b.type='button';
            b.onclick=async()=>{try{await fn(b)}catch(e){error(e)}};
            return b;
        }
        async function api(path,method='GET',body){
            const url=new URL(client.getUrl('TasiaYouTube/Api/'+path),location.href);
            if(url.origin!==location.origin || client.getCurrentUserId()!==user) throw Error('Open the bundled Jellyfin Web client and sign in again.');
            const r=await fetch(url,{method,signal:lifetime.signal,cache:'no-store',
                headers:{Accept:'application/json; profile="CamelCase"',Authorization:'MediaBrowser Token="'+client.accessToken()+'"','Content-Type':'application/json'},
                body:body===undefined?undefined:JSON.stringify(body)});
            const text=await r.text();
            let data;
            try{data=text?JSON.parse(text):null}catch{}
            if(!r.ok)throw Error(data?.error || (r.status===401?'Sign in again or check YouTube access.':'Request failed (HTTP '+r.status+').'));
            return data;
        }
        function play(id,title){
            if(!videoId.test(id)) throw Error('Invalid video link.');
            const line=make('div',null,'line');
            line.append(make('b',title || id),external('Open on YouTube ↗',yt+'watch?v='+id),button('Stop',()=>player.replaceChildren()));
            const frame=make('iframe');
            frame.title=title || 'YouTube player';
            frame.allow='autoplay; encrypted-media; picture-in-picture; fullscreen';
            frame.allowFullscreen=true;
            frame.referrerPolicy='strict-origin-when-cross-origin';
            frame.src=yt+'embed/'+id+'?autoplay=1&playsinline=1&rel=0&origin='+encodeURIComponent(location.origin);
            player.replaceChildren(line,frame,make('small','If embedding is disabled, use Open on YouTube.'));
            player.scrollIntoView({block:'nearest'});
            api('opened/'+id,'POST',title || '').catch(error);
        }
        function card(kind,id,v){
            if(!id || (kind==='video'&&!videoId.test(id))) return;
            const article=make('article');
            const title=v.title || id;
            if(kind==='local'){
                article.style.cssText='background:#212330;padding:16px;border-radius:14px';
                article.append(button(title,()=>load('feed',id)),make('small','Latest public videos'),
                    button('Remove',async()=>{
                        if(!confirm('Remove '+title+' from My channels?'))return;
                        await api('local/'+id,'DELETE');article.remove();
                    }));
                grid.append(article);return;
            }
            const main=kind==='channel'?(account.connected?button('',()=>load('channel',id)):external('',yt+'channel/'+encodeURIComponent(id))):
                kind==='playlist'&&!account.connected?external('',yt+'playlist?list='+encodeURIComponent(id)):
                button('',()=>kind==='playlist'?load('playlist',id):play(id,title));
            const image=make('img');
            image.loading='lazy'; image.alt='';image.referrerPolicy='no-referrer';
            const src=v.thumbnailUrl || (kind==='video'?'https://i.ytimg.com/vi/'+id+'/mqdefault.jpg':'');
            if(/^https:\/\//.test(src)) image.src=src;
            main.append(image,make('b',title),make('small',kind==='video'?v.channelTitle || 'Play video':kind==='channel'?(account.connected?'Channel videos':'Channel ↗'):'Playlist'));
            article.append(main);
            if(kind==='video'){
                article.append(button(favorites.has(id)?'♥ Saved':'♡ My YouTube',async b=>{
                    const remove=favorites.has(id);
                    await api('favorites/'+id,remove?'DELETE':'POST',remove?undefined:title);
                    if(remove)favorites.delete(id);else favorites.add(id);
                    b.textContent=remove?'♡ My YouTube':'♥ Saved';
                    if(remove&&current==='favorites')article.remove();
                }),button('Bookmark',async b=>{await api('bookmarks/'+id,'POST');b.textContent='Bookmarked'}));
            }
            if(kind==='channel')article.append(button('+ My channels',async b=>{
                await api('local','POST',[{id,title}]);b.textContent='Saved privately';
            }));
            if(kind==='video' && canPublish)article.append(button('+ Shared',async b=>{
                if(!confirm('Share this public video in the Jellyfin YouTube library? Anyone with access to that library can see it.'))return;
                await api('native','POST',{url:yt+'watch?v='+id,title});
                b.textContent='Added to Jellyfin';
            }));
            grid.append(article);
        }
        function syncTools(panel){
            const area=make('div'),state=make('p','Checking automatic sync…');
            const help=make('small','One browser per profile. Pair again to replace it. A pairing code is private and expires after 10 minutes.');
            const output=make('input');
            output.readOnly=true;output.hidden=true;output.setAttribute('aria-label','Private pairing code');
            output.style.width='100%';
            output.onclick=()=>output.select();
            const pair=button('Pair browser',async()=>{
                const url=new URL(client.getUrl('TasiaYouTube/Api/sync'),location.href);
                if(url.protocol!=='https:'&&!['localhost','127.0.0.1'].includes(url.hostname))
                    throw Error('Open Jellyfin over HTTPS to pair.');
                const result=await api('sync','POST',{});
                url.search='';url.pathname+='/'+result.profile;
                output.value=url.href+'#'+result.code;
                output.hidden=false;output.select();
                state.textContent='Copy this private code into the extension on the YouTube subscriptions page.';
                try{await navigator.clipboard.writeText(output.value);state.textContent='Code copied. Open YouTube subscriptions and paste it into the extension.'}catch{}
                revoke.hidden=false;
            });
            const revoke=button('Disconnect browser',async()=>{
                if(!confirm('Revoke browser access and remove synced channels? Manual imports will stay.'))return;
                await api('sync','DELETE');
                await load('local');
            });
            revoke.hidden=true;
            area.append(make('b','Automatic sync'),state,pair,revoke,output,make('br'),help);
            panel.append(area,make('hr'));
            api('sync').then(s=>{
                if(!output.hidden)return;
                state.textContent=s.paired?'Paired · '+s.channels+' channels · '+(s.lastSync?new Date(s.lastSync).toLocaleString():'Waiting for first sync'):'Pair once to sync without CSV.';
                revoke.hidden=!s.paired;
            }).catch(error);
        }
        function localTools(){
            const panel=make('section');
            panel.style.cssText='width:100%;padding:16px;background:#1a1b24;border-radius:16px';
            const hint=make('p','Paste channel links, a single @handle, or select subscriptions.csv from Google Takeout. Only channel IDs and titles are saved on this Jellyfin account. Handles use the server API key.');
            const box=make('textarea');
            box.placeholder='https://www.youtube.com/channel/UC…';
            box.setAttribute('aria-label','Channel links');
            box.style.cssText='box-sizing:border-box;width:100%;background:#101118;color:white;border:1px solid #52586a;padding:12px;border-radius:10px';
            const file=make('input');
            file.type='file';file.accept='.csv';file.setAttribute('aria-label','Takeout CSV');
            const preview=make('p');
            let pending=[];
            function parse(text){
                pending=[];save.disabled=true;
                if(text.length>2000000)throw Error('Use a smaller list.');
                const entries=new Map();
                let skipped=0;
                for(let line of text.trim().split(/\r?\n/)){
                    line=line.trim();
                    if(!line)continue;
                    const csv=line.match(/^"?(UC[\w-]{22})"?[,;]"?https?:\/\/(?:www\.)?youtube\.com\/channel\/\1\/?"?[,;](.*)$/i);
                    const link=line.match(/^(?:https?:\/\/(?:www\.|m\.)?youtube\.com\/channel\/)?(UC[\w-]{22})(?:[/?#].*)?$/);
                    if(csv||link){
                        const id=(csv||link)[1];
                        const title=csv?csv[2].replace(/^"(.*)"$/,'$1').replace(/""/g,'"').trim().slice(0,180):id;
                        entries.set(id,{id,title:title||id});
                    }else skipped++;
                }
                pending=[...entries.values()];
                const handle=text.trim().match(/^(?:https?:\/\/(?:www\.|m\.)?youtube\.com\/)?(@[\p{L}\p{M}\p{N}._-]{1,60})(?:[/?#][^\s]*)?$/u);
                if(handle){pending=[handle[1]];skipped=0}
                preview.textContent=pending.length+' unique · '+skipped+' skipped (including headers) · '+pending.slice(0,3).map(x=>x.title||x).join(', ');
                save.disabled=!pending.length||pending.length>2000;
            }
            const save=button('Import privately',async b=>{
                b.disabled=true;
                try{
                    const entries=typeof pending[0]==='string'?[await api('local/resolve','POST',pending[0])]:pending;
                    if(!panel.isConnected)return;
                    const result=await api('local','POST',entries);
                    if(!panel.isConnected)return;
                    await load('local');
                    if(current==='local')msg.textContent=result.added+' new channels saved. Duplicates merged.';
                }finally{b.disabled=false}
            });
            save.disabled=true;
            box.oninput=()=>{file.value='';try{parse(box.value)}catch(e){error(e)}};
            file.onchange=async()=>{
                pending=[];save.disabled=true;preview.textContent='';box.value='';
                const chosen=file.files[0];
                if(!chosen)return;
                try{
                    if(!/\.csv$/i.test(chosen.name)||chosen.size>2000000)throw Error('Select subscriptions.csv up to 2 MB.');
                    const text=await chosen.text();
                    if(file.files[0]===chosen)parse(text);
                }catch(e){error(e)}
            };
            syncTools(panel);
            panel.append(make('b','My channels · no Google sign-in required'),hint,box,file,save,preview,
                external('Browser extension ↗','https://github.com/tasia-ai/jellyfin-extensions/tree/main/tools/YouTubeChannels'),external('Google Takeout ↗','https://takeout.google.com/'));
            options.append(panel);
        }
        async function load(section,term='',page=''){
            const seq=++generation;
            current=section;
            grid.replaceChildren(); options.replaceChildren(); $('footer').replaceChildren();
            msg.textContent='Loading…';
            for(const b of $('nav').children)b.setAttribute('aria-pressed',String(b.dataset.section===section));
            const params=new URLSearchParams({pageToken:page});
            try{
                let result;
                if(section==='local'||section==='feed'){
                    if(section==='local')localTools();
                    else options.append(button('Back to My channels',()=>load('local')));
                    const list=await api(section==='local'?'local':'local/'+encodeURIComponent(term));
                    if(seq!==generation)return;
                    for(const item of list)card(section==='local'?'local':'video',item.id,item);
                } else if(section==='search'){
                    term=term.trim();
                    if(!term){msg.textContent='Search for a video or paste a YouTube link.';input.focus();return}
                    searchTerm=term;input.value=term;
                    if(/^https?:\/\//i.test(term)){
                        const item=await api('extract-video-id?url='+encodeURIComponent(term));
                        if(seq!==generation)return;
                        msg.textContent='';play(item.videoId,'YouTube');return;
                    }
                    options.append(external('Search on YouTube ↗',yt+'results?search_query='+encodeURIComponent(term)));
                    params.set('q',term);
                    result=await api('search?'+params);
                    if(seq!==generation)return;
                    for(const v of result.videos || [])card('video',v.videoId,v);
                    for(const c of result.channels || [])card('channel',c.channelId,c);
                    for(const p of result.playlists || [])card('playlist',p.playlistId,p);
                } else if(['liked','subscriptions','playlists','playlist','channel'].includes(section)){
                    params.set('id',term);
                    result=await api('library/'+section+'?'+params);
                    if(seq!==generation)return;
                    for(const item of result.items)card(section==='subscriptions'?'channel':section==='playlists'?'playlist':'video',item.id,item);
                    if(section==='channel')options.append(button('Back to subscriptions',()=>load('subscriptions')),external('Open channel ↗',yt+'channel/'+encodeURIComponent(term)));
                    if(section==='playlist')options.append(button('Back to playlists',()=>load('playlists')));
                } else {
                    const list=await api(section==='history/recent'?section+'?details=true':section);
                    if(seq!==generation)return;
                    if(section.startsWith('history/')){
                        const settings=await api('history/enabled');
                        if(seq!==generation)return;
                        options.append(button(settings.enabled?'Pause local history':'Resume local history',async()=>{
                            await api('history/enabled','POST',!settings.enabled);await load(section);
                        }),button('Clear this list',async()=>{if(confirm('Clear this Jellyfin history?')){await api(section,'DELETE');await load(section)}}),
                        external('Full YouTube history ↗',yt+'feed/history'));
                    }
                    for(const item of list) {
                        if(section==='history/search')grid.append(button(item,()=>load('search',item)));
                        else if(typeof item==='string')card('video',item,{});else card('video',item.id,item);
                    }
                }
                msg.textContent=grid.children.length?'':'No results here yet.';
                if(result?.prevPageToken)$('footer').append(button('Previous',()=>load(section,term,result.prevPageToken)));
                if(result?.nextPageToken)$('footer').append(button('Next',()=>load(section,term,result.nextPageToken)));
            }catch(e){if(seq===generation)error(e)}
        }
        async function refresh(){
            const wasConnected=account.connected;
            account=await api('account');
            $('#account').hidden=!account.allowed;
            $('#account').textContent=account.connected?'Disconnect YouTube':'Connect YouTube';
            $('nav').replaceChildren();
            for(const [key,label] of [['search','Search'],['local','My channels'],['subscriptions','Google subscriptions'],['liked','Liked videos'],['playlists','My playlists'],['favorites','Favorites'],['bookmarks','Bookmarks'],['history/recent','Recently opened in Jellyfin'],['history/search','Search history']]){
                if(!account.allowed && ['subscriptions','liked','playlists'].includes(key))continue;
                const b=button(label,()=>{
                    if(!account.connected && ['subscriptions','liked','playlists'].includes(key)){
                        msg.textContent=account.configured?'Connect YouTube to open this section.':'Ask your administrator to configure Google sign-in.';return;
                    }
                    return load(key,key==='search'?searchTerm:'');
                });
                b.dataset.section=key;
                b.setAttribute('aria-pressed',String(key===current));
                $('nav').append(b);
            }
            if(!wasConnected&&account.connected)msg.textContent='YouTube connected. Choose a library section.';
        }
        $('#account').onclick=async()=>{
            try{
                if(account.connected){
                    if(!confirm('Remove this YouTube connection and revoke the Google grant?'))return;
                    const r=await api('account','DELETE');
                    player.replaceChildren();await refresh();await load('search');
                    msg.textContent=r.revoked?'Disconnected.':'Disconnected locally. Remove access in your Google account too.';
                }else if(!account.configured){
                    msg.textContent='Google sign-in requires OAuth credentials in Dashboard → Tasia YouTube Browser.';
                }else{
                    popup=window.open('about:blank','_blank');
                    if(!popup)throw Error('Allow popups for this Jellyfin server.');
                    popup.opener=null;
                    const redirect=new URL(client.getUrl('TasiaYouTube/callback'),location.href).href;
                    const result=await api('account','POST',redirect);
                    popup.location.replace(result.url);
                    msg.textContent='Finish Google sign-in, then return to this tab.';
                    options.replaceChildren(button('Refresh connection',refresh));
                }
            }catch(e){if(popup&&!popup.closed)popup.close();error(e)}
        };
        window.addEventListener('focus',()=>{if(popup)refresh().catch(error)},{signal:lifetime.signal});
        $('form').onsubmit=e=>{e.preventDefault();load('search',input.value)};
        $('#close').onclick=()=>modal.close();
        modal.onclose=()=>{lifetime.abort();modal.remove()};
        document.body.append(modal);modal.showModal();input.focus();
        msg.textContent='Search YouTube, paste a link or explore your library.';
        if(initial?.video && videoId.test(initial.video))play(initial.video,initial.title);
        refresh().catch(e=>{input.disabled=true;$('form button').disabled=true;$('#account').disabled=true;error(e)});
        api('config').then(cfg=>canPublish=cfg.canPublish).catch(()=>{});
        api('favorites').then(ids=>favorites=new Set(ids)).catch(error);
    };
    // Keep the native play button intact. An explicit second choice lets the
    // YouTube iframe handle playback when MP4 resolution is unavailable.
    let pendingDetails='';
    async function details(){
        const hash=location.hash,client=window.ApiClient;
        const id=new URLSearchParams(hash.split('?')[1]).get('id');
        const user=client?.getCurrentUserId?.();
        const key=user+'|'+hash;
        for(const old of document.querySelectorAll('.ty-inline-play')){
            if(old.dataset.key!==key)old.remove();
        }
        if(!user||!/^#!?\/?details\?/i.test(hash)||!id||!/^[a-f0-9-]{32,36}$/i.test(id))return;
        const buttons=document.querySelector('.itemDetailPage:not(.hide) .mainDetailButtons');
        if(!buttons||buttons.querySelector('.ty-inline-play')||pendingDetails===key)return;
        pendingDetails=key;
        try{
            const item=await client.getItem(user,id);
            const video=item?.ProviderIds?.TasiaYouTube;
            if(!video||!videoId.test(video)||item.Type!=='Video'||hash!==location.hash||
                user!==client.getCurrentUserId()||!buttons.isConnected||buttons.querySelector('.ty-inline-play'))return;
            const button=make('button','▶ YouTube','ty-inline-play');
            button.dataset.key=key;
            button.type='button';
            button.title='Play inside Jellyfin Web using the YouTube player';
            button.style.cssText='background:#b61e35;color:white;border:0;border-radius:20px;padding:10px 16px;cursor:pointer;font:600 14px system-ui;white-space:nowrap';
            button.onclick=()=>{
                if(location.hash===hash&&client.getCurrentUserId()===user)
                    window.tasiaOpenYouTube({video,title:item.Name});
            };
            buttons.querySelector('.btnPlay')?.after(button);
        }catch{/* Ordinary or inaccessible Jellyfin items keep their original controls. */}
        finally{if(pendingDetails===key)pendingDetails=''}
    }
    window.addEventListener('hashchange',details);
    document.addEventListener('viewshow',details,true);
    details();
    function home(){
        if(dialog?.open && dialog.dataset.route!==location.hash) dialog.close();
        const section=document.querySelector('#homeTab .homeSectionsContainer');
        const title=section?.querySelector('h2.sectionTitle') || section;
        if(section?.querySelector('.ty-launch'))return;
        if(!title || title.querySelector('.ty-launch') || !window.ApiClient?.accessToken())return;
        const b=make('button','▶ YouTube','ty-launch');
        b.style.cssText='margin-inline-start:1em;background:#b61e35;color:white;border:0;border-radius:.6em;cursor:pointer;font:600 14px system-ui;padding:.45em .9em;vertical-align:middle';
        b.onclick=e=>{e.preventDefault();e.stopPropagation();window.tasiaOpenYouTube()};
        if(title===section)title.prepend(b);else title.append(b);
    }
    const observer=new MutationObserver(records=>{
        if(location.hash.includes('details?')&&records.some(r=>Array.from(r.addedNodes).some(n=>
            n.nodeType===1&&(n.matches('.mainDetailButtons,.itemDetailPage')||n.querySelector('.mainDetailButtons')))))details();
        if(records.some(r=>Array.from(r.addedNodes).some(n=>n.nodeType===1 && (n.matches('.sectionTitle,#homeTab') || n.querySelector('.sectionTitle')))))home();
    });
    observer.observe(document.body,{childList:true,subtree:true});
    window.addEventListener('hashchange',home);
    window.navigation?.addEventListener('currententrychange',home);
    home();
})();
