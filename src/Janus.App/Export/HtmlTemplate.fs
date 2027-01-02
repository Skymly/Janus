module Janus.App.HtmlTemplate

// The offline document uses the same semantic colours as the two desktop themes.
let private palette (p: Theme.Palette) =
    let rgb (brush: Avalonia.Media.Immutable.ImmutableSolidColorBrush) =
        let c = brush.Color
        $"rgb({c.R},{c.G},{c.B})"
    [ "bg",p.CanvasBg; "fg",p.Text; "dim",p.TextSecondary; "tint",p.SidebarBg
      "soft",p.SurfaceHover; "line",p.BorderSubtle; "blue",p.Accent; "tag",p.AccentSoft
      "ok",p.Success; "warn",p.Warning; "bad",p.Danger; "plus",p.DiffAddBg; "minus",p.DiffDelBg ]
    |> List.map (fun (name,brush) -> "--" + name + ":" + rgb brush)
    |> String.concat ";"

let style =
    let light = palette Theme.lightPalette
    let dark = palette Theme.darkPalette
    ":root{color-scheme:light;" + light + "}@media(prefers-color-scheme:dark){:root{color-scheme:dark;" + dark +
    "}}:root[data-theme=dark]{color-scheme:dark;" + dark + "}:root[data-theme=light]{color-scheme:light;" + light + "}" +
    """
*{box-sizing:border-box}body{margin:0;font:16px/1.85 system-ui,"Microsoft YaHei",sans-serif;color:var(--fg);background:var(--bg);overflow-wrap:anywhere}
html{scroll-padding-top:5rem}a{color:var(--blue);text-underline-offset:.24em}
nav,nav div,footer,.actions,header,.bar{display:flex;align-items:center;gap:.7rem;flex-wrap:wrap}
nav{position:sticky;top:0;z-index:2;padding:.7rem 4%;border-bottom:1px solid var(--line);background:var(--bg);justify-content:space-between}
.brand{font-size:19px;letter-spacing:-.04em;font-weight:700;color:var(--fg);text-decoration:none}
.brand i{color:var(--blue);font-style:normal}nav div{gap:.28rem}
button,select,nav a:not(.brand){background:transparent;border:0;font:inherit;color:var(--dim);cursor:pointer;border-radius:.5rem;padding:.3rem .6rem;text-decoration:none}
button:hover,select:hover,nav a:hover{background:var(--soft)}option{background:var(--bg)}
[aria-pressed=true],.badge{color:var(--blue);background:var(--tag)}.badge{padding:.1rem .55rem;border-radius:.45rem}
main{width:min(48rem,90%);margin:3rem auto 5rem}
h1,h2,h3,h4,h5,h6{line-height:1.48;text-wrap:pretty}h1{font-size:clamp(1.5rem,3.1vw,2rem);letter-spacing:-.025em;margin:.75rem 0 1rem}
h2{font-size:1.15rem;margin:0}h3{font-size:.93rem;margin:0 0 .55rem}h4,h5,h6{font-size:1.06rem;margin:1.3rem 0 .5rem}
p{margin:.65rem 0}article>:first-child{margin-top:0}article>:last-child{margin-bottom:0}
nav,small,.meta,footer,header,.actions,summary,.beat,button,.bar{font-size:14px;color:var(--dim)}
.meta{padding:.9rem 1.2rem;background:var(--tint);border-radius:.85rem}
dl{display:grid;grid-template-columns:max-content auto;gap:.3rem 1.2rem;margin:.8rem 0 .1rem}dd{margin:0;color:var(--fg)}
summary{cursor:pointer}summary:hover{color:var(--fg)}.bar{margin-top:2rem;padding-top:1rem;border-top:1px solid var(--line)}.bar h2{color:var(--fg)}
article,.plan{margin:1.6rem 0}article.user{background:var(--soft);border-radius:1.25rem;padding:.9rem 1.25rem;margin-left:auto;width:fit-content;max-width:92%}
.user h3{color:var(--dim)}.agent h3{color:var(--blue)}.beat{border-left:2px solid var(--line);padding-left:.9rem;margin:1.3rem 0}
.beat section{margin:.4rem 0}.bad,.error{color:var(--bad)}.warn{color:var(--warn)}.done{color:var(--ok)}
.plan{border-radius:.85rem;border:1px solid var(--line);padding:1rem 1.25rem}.plan div{font-size:.94rem}.plan b{display:inline-block;width:1.5rem}
hr{border:0;border-top:1px solid var(--line);margin:1.7rem 0}blockquote{margin:1rem 0;color:var(--dim);border-left:3px solid var(--line);padding-left:1rem}
ul,ol{padding-left:1.5rem}li{margin:.35rem 0}table{display:block;overflow:auto;border-collapse:collapse}th,td{padding:.5rem .8rem;border:1px solid var(--line)}th{background:var(--tint)}
code,pre{font: .9em/1.6 ui-monospace,Consolas,monospace;background:var(--tint);color:var(--fg);border-radius:.4rem}
code{padding:.16em .32em}pre code{padding:0;font:inherit}pre{position:relative;padding:1rem;overflow:auto;tab-size:4}
pre:has(button){padding-top:2.6rem}pre button{position:absolute;right:.6rem;top:.25rem;font:13px system-ui}
.kw{color:var(--blue)}.str{color:var(--ok)}.note{color:var(--dim)}.add{background:var(--plus)}.del{background:var(--minus)}
footer{margin-top:3rem;border-top:1px solid var(--line);padding-top:1rem;justify-content:space-between}
@media(max-width:620px){nav{position:static;padding:.6rem 5%}nav div{gap:0}main{margin:1.6rem auto}button,select,nav a:not(.brand){padding:.25rem .4rem}body{font-size:15px}dl{display:block}dt{margin-top:.5rem}}
@media print{nav,button,.actions,footer a{display:none}main{width:auto;margin:0}pre{white-space:pre-wrap}h1,h2,h3{break-after:avoid}}
"""

// Only this fixed script receives a nonce. Treat code samples as text, including while highlighting.
let script = """
const get=id=>document.getElementById(id);
get('theme').onchange=e=>document.documentElement.dataset.theme=e.target.value;
get('turn').onchange=e=>{location.hash=e.target.value;e.target.selectedIndex=0};
const toggle=get('trace');
if(toggle){
  if(!document.querySelector('details.beat'))toggle.hidden=true;
  toggle.onclick=()=>{
    const show=toggle.getAttribute('aria-pressed')!=='true';
    document.querySelectorAll('details.beat,.beat details').forEach(el=>el.open=show);
    toggle.setAttribute('aria-pressed',String(show));
    toggle.textContent=show?'收起轨迹':'展开轨迹';
  };
}
for(const code of document.querySelectorAll('pre>code')){
  const text=code.textContent, lang=code.className;
  const copy=document.createElement('button');
  copy.textContent='复制代码';
  copy.onclick=async()=>{
    try{await navigator.clipboard.writeText(text);copy.textContent='已复制'}
    catch{const range=document.createRange();range.selectNodeContents(code);const sel=getSelection();sel.removeAllRanges();sel.addRange(range);copy.textContent='已选中，请复制'}
    setTimeout(()=>copy.textContent='复制代码',1800);
  };
  code.parentNode.prepend(copy);
  if(!lang||lang==='language-text'||text.length>350000)continue;
  const tokens=/("(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*')|(\/\/.*|# .*)|(\b(?:class|function|let|var|const|import|from|if|else|while|for|return|def|true|false|null|new|public|private|static|async|await|using|type|match|with|do|in)\b|\b\d+\b|<\/?[\w-]+)/g;
  const frag=document.createDocumentFragment();
  function span(value,cls){const node=document.createElement('span');node.className=cls;node.textContent=value;frag.append(node)}
  if(lang==='language-diff'){
    for(const line of text.split(/(?<=\n)/))span(line,line.startsWith('+')?'add':line.startsWith('-')?'del':line.startsWith('@@')?'kw':'');
  }else{
    let pos=0;
    for(const m of text.matchAll(tokens)){
      frag.append(text.slice(pos,m.index));
      span(m[0],m[1]?'str':m[2]?'note':'kw');
      pos=m.index+m[0].length;
    }
    frag.append(text.slice(pos));
  }
  code.replaceChildren(frag);
}
"""
