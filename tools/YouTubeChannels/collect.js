// Read the channel cards rendered by YouTube. No account credentials are passed into the page.
async function collect(){
    if(location.origin!=='https://www.youtube.com'||location.pathname.replace(/\/$/,'')!=='/feed/channels')
        throw Error('Open the channels page');
    const avatar=()=>document.querySelector('#avatar-btn img,button#avatar-btn yt-img-shadow img')?.src?.split('=')[0]||'';
    const initial=avatar();
    const seen=new Map(),unresolved=new Set(),top=scrollY;
    let stable=0,last='',complete=false;
    try{
        for(let step=0;step<120;step++){
            if(location.pathname.replace(/\/$/,'')!=='/feed/channels')throw Error('Page changed');
            for(const card of document.querySelectorAll('ytd-channel-renderer,ytd-grid-channel-renderer,yt-lockup-view-model')){
                const data=card.data?.channelRenderer||card.data||{};
                const anchor=card.querySelector('a[href^="/channel/"],a[href^="/@"],a[href^="https://www.youtube.com/channel/"]');
                const path=anchor?.pathname||'';
                const id=[data.channelId,data.navigationEndpoint?.browseEndpoint?.browseId,
                    data.contentId,card.getAttribute('channel-id'),path.split('/channel/')[1]?.split('/')[0]]
                    .find(value=>typeof value==='string'&&/^UC[\w-]{22}$/.test(value));
                if(!id){unresolved.add(path||card.textContent.slice(0,100));continue}
                unresolved.delete(path);
                const name=card.querySelector('#channel-title,#text.ytd-channel-name,.yt-lockup-metadata-view-model__title')?.textContent ||
                    data.title?.simpleText || data.title?.runs?.[0]?.text || anchor?.textContent || id;
                seen.set(id,String(name).replace(/\s+/g,' ').trim().slice(0,160)||id);
            }
            const signature=seen.size+':'+unresolved.size+':'+document.documentElement.scrollHeight;
            stable=signature===last?stable+1:0;last=signature;
            if(stable>=5 && seen.size>0){complete=true;break}
            if(!seen.size && step>14)break;
            window.scrollTo(0,document.documentElement.scrollHeight);
            await new Promise(resolve=>setTimeout(resolve,700));
        }
    }finally{window.scrollTo(0,top)}
    return {rows:[...seen],skipped:unresolved.size,complete,avatar:initial===avatar()?initial:''};
}

