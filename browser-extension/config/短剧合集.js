// ==UserScript==
// @name         短剧 M3U8 爬取器合集（8 站合一 · 域名自动分发）
// @namespace    http://tampermonkey.net/
// @version      1.3
// @note         野果模块内联自 config/野果短剧.js（v18.10）—— 改野果时必须两处同步，否则合集里的旧模块会盖掉单站脚本
// @description  整合 57短剧 / 2048 / 橙果 / 黄瓜 / 黄果 / 荔枝 / 野果 / 柚子；按域名自动启用对应模块，保留各站点原有 Hook 逻辑
// @author       You
// @run-at       document-start
// @match        https://57duanju.net/*
// @match        https://www.57duanju.net/*
// @match        https://57cg9.com/*
// @match        https://www.57cg9.com/*
// @match        *://2048ai.vip/*
// @match        *://*.2048ai.vip/*
// @match        https://chengguodj.com/play/*
// @match        https://*.chengguodj.com/play/*
// @match        https://*.vraufytk.cc/play/*
// @match        https://hgaihub.com/video/*
// @match        https://*.hgaihub.com/video/*
// @match        https://huangguoai.com/video/*
// @match        https://huangguoac.com/video/*
// @match        https://ys8y.qxeylvrkf.cc/*
// @match        *://liz01.com/drama/*
// @match        *://liz02.com/drama/*
// @match        *://liz03.com/drama/*
// @match        *://liz04.com/drama/*
// @match        *://liz05.com/drama/*
// @match        *://liz06.com/drama/*
// @match        *://liz07.com/drama/*
// @match        *://liz08.com/drama/*
// @match        *://liz09.com/drama/*
// @match        *://liz10.com/drama/*
// @match        *://*.agvibdto.cc/*
// @match        *://*.yeguodj.com/*
// @match        *://*.jtzatly.cn/*
// @match        *://youzidj.com/*
// @match        *://*.youzidj.com/*
// @include      /^https?:\/\/liz\d+\.com\/drama\//
// @include      /^https?:\/\/lizdj\d+\.com\/drama\//
// @grant        GM_xmlhttpRequest
// @grant        GM_setValue
// @grant        GM_getValue
// @grant        GM_registerMenuCommand
// @connect      *
// ==/UserScript==
!function(){"use strict";
const e=location.hostname.toLowerCase(),t=location.pathname;
/^(?:www\.)?(?:57duanju\.net|57cg9\.com)$/.test(e)&&function(){
const e={LINK_SELECTOR:'a[href^="/events/"]',MAX_ITEMS:0,KEEP_QUERY:!0,CONCURRENCY:5,WORKER_DELAY:150,DEDUPE_MODE:"strict",SHOW_SKIPPED:!0,TXT_NAMING:"title-ep",
M3U8_TXT_FORMAT:"fluent",
M3U8_FIELDS:["name","url","full-request"],
M3U8_FIELD_SEP:"#",OUTPUT_EXT:".txt",M3U8_OUTPUT_SUFFIX:"_m3u8",PAD_WIDTH:2,FILENAME_PREFIX:"",FILENAME_SUFFIX:"",FILENAME_WITH_DATE:!1,
STREAM_EXT:"m3u8",
ENABLE_M3U8:!0,
SNIFF_PERFORMANCE:!0,SAVE_DIR:"E:/Downloads",EMBED_REFERER:!0,EMBED_USER_AGENT:!0,USER_AGENT:"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/154.0.0.0 Safari/537.36 Edg/154.0.0.0",EMBED_COOKIE:!0,EMBED_ORIGIN:!0,EMBED_CDN_AUTH:!1,EMBED_TOKEN:!1,TOKEN_KEYS:["token","access_token","authToken","auth","jwt","Authorization"]};let t=!1;
function n(e){return e?/^https?:\/\//i.test(e)?e:e.startsWith("//")?location.protocol+e:e.startsWith("/")?location.origin+e:location.origin+"/"+e:""}function o(e){return String(null==e?"":e).replace(/[&<>"']/g,e=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[e]))}function r(t){return String(t).padStart(e.PAD_WIDTH,"0")}function a(e){if(!e)return"untitled";let t=String(e).replace(/[<>:"/\\|?*\x00-\x1F]/g,"_").replace(/\s+/g," ").replace(/^[\s.]+|[\s.]+$/g,"").trim();return/^(CON|PRN|AUX|NUL|COM\d|LPT\d)$/i.test(t)&&(t="_"+t),t.length>80&&(t=t.slice(0,80).trim()),t||"untitled"}function i(e){if(!e)return{start:0,end:0};let t=e.match(/第\s*(\d+)\s*[-–~—至到]\s*(\d+)\s*集/);return t?{start:+t[1],end:+t[2]}:(t=e.match(/第\s*(\d+)\s*集/),t?{start:+t[1],end:+t[1]}:(t=e.match(/(\d+)\s*[-–~—至到]\s*(\d+)\s*集/),t?{start:+t[1],end:+t[2]}:(t=e.match(/(\d+)\s*集/),t?{start:+t[1],end:+t[1]}:(t=e.match(/(\d+)\s*[-–~—至到]\s*(\d+)/),t?{start:+t[1],end:+t[2]}:{start:0,end:0}))))}function l(e){if(!e)return"";const t=[/第\s*\d+\s*[-–~—至到]\s*\d+\s*集/,/第\s*\d+\s*集/,/\d+\s*[-–~—至到]\s*\d+\s*集/,/\d+\s*集/,/\d+\s*[-–~—至到]\s*\d+/];let n=1/0;for(const o of t){const t=o.exec(e);t&&t.index<n&&(n=t.index)}if(n!==1/0&&n>0){let t=e.slice(0,n).trim();return t=t.replace(/[\s\-_·,，。.、:：]+$/,""),t}return e.trim()}function s(e){if(!e)return 0;const t=Date.now(),n=(new Date).getFullYear();let o;if(o=e.match(/(\d+)\s*分钟前/))return t-60*+o[1]*1e3;if(o=e.match(/(\d+)\s*小时前/))return t-3600*+o[1]*1e3;if(e.includes("昨天"))return t-864e5;if(e.includes("前天"))return t-1728e5;if(o=e.match(/(\d+)\s*天前/))return t-86400*+o[1]*1e3;if(o=e.match(/(\d+)\s*月\s*(\d+)\s*日/)){const e=new Date(n,+o[1]-1,+o[2]);return e.getTime()>t+864e5&&e.setFullYear(n-1),e.getTime()}return 0}function c(e){return navigator.clipboard&&navigator.clipboard.writeText?navigator.clipboard.writeText(e):new Promise((t,n)=>{const o=document.createElement("textarea");o.value=e,o.style.cssText="position:fixed;top:-1000px;left:-1000px;opacity:0;",document.body.appendChild(o),o.select();try{document.execCommand("copy"),t()}catch(e){n(e)}document.body.removeChild(o)})}
/**
         * ★ HTML 实体反转义（关键修复）
         * 防止正则跨越 JSON 边界：把 &quot; 还原成 " 后，正则会在此处正确截断。
         * 顺序：具体实体先处理，&amp; 最后处理（避免误转义 &amp;quot;）。
         */
function u(){try{return document.cookie||""}catch{return""}}function d(){return location.origin}function p(){try{for(const t of e.TOKEN_KEYS){const e=localStorage.getItem(t)||sessionStorage.getItem(t);if(e)return e}}catch(e){}return""}
function g(t,n){const o=[];let r=null;try{r=new URL(t||location.href,location.href)}catch(e){}o.push("GET "+(r?r.href:t||"")+" HTTP/1.1"),r&&o.push("Host: "+r.host),o.push("Referer: "+(n||location.href));try{o.push("User-Agent: "+(e.USER_AGENT||navigator.userAgent||""))}catch(e){}try{const e=document.cookie||"";e&&o.push("Cookie: "+e)}catch(e){}try{o.push("Origin: "+location.origin)}catch(e){}
try{if("function"==typeof getFingerprintHeaders){const e=getFingerprintHeaders(t);for(const t in e)null!=e[t]&&""!==e[t]&&o.push(t+": "+e[t])}}catch(e){}
try{if("function"==typeof getCdnAuth){const e=getCdnAuth();e&&e.key&&e.value&&o.push(e.key+": "+e.value)}}catch(e){}return o.join("; ")}function f(t,n,o){const r={name:t||"video",url:n,referer:e.EMBED_REFERER?o||location.href:"",ua:e.EMBED_USER_AGENT?e.USER_AGENT:"",cookie:e.EMBED_COOKIE?u():"","full-request":g(n,o),token:e.EMBED_TOKEN?p():""};return(e.M3U8_FIELDS||["name","url"]).map(e=>null!=r[e]?String(r[e]):"").join(e.M3U8_FIELD_SEP||"#")}
function h(e){return/\.m3u8(?:\?|#|$)/i.test(e||"")}function y(){return e.STREAM_EXT||"m3u8"}
function m(e){if(!e)return"";try{const t=(new DOMParser).parseFromString(e,"text/html"),n=[],o=t.querySelector("h1");o&&n.push(o.textContent.trim());const r=t.querySelector("h2");r&&n.push(r.textContent.trim());const a=t.querySelector('meta[property="og:title"]');a&&n.push((a.getAttribute("content")||"").trim()),t.title&&n.push(t.title.trim());const l=n.filter(Boolean).map(e=>e.replace(/\s*[-|_·—]\s*57.*$/i,"").trim()).filter(Boolean);if(!l.length)return"";for(const e of l){if(i(e).start>0)return e}return l[0]}catch(e){return console.warn("[57duanju] 详情页标题解析失败:",e),""}}
/**
         * ★ 安全加入 URL：作为第二道防线，剔除 HTML 实体残留、非 m3u8 结果。
         */
function b(e,t){if(!t)return;let n=String(t).trim();
n=n.replace(/&(?:quot|#34|#39|apos|lt|gt|amp);[\s\S]*$/i,""),
n=n.replace(/["'`{}<>]+$/,""),
/\.m3u8(?:\?[^\s]*)?(?:#\S*)?$/i.test(n)&&e.add(x(n))}function E(e){const t=new Set,o=y(),r=(a=e,a?String(a).replace(/&quot;/g,'"').replace(/&#34;/g,'"').replace(/&#39;/g,"'").replace(/&apos;/g,"'").replace(/&lt;/g,"<").replace(/&gt;/g,">").replace(/&amp;/g,"&"):"").replace(/\\u002F/gi,"/").replace(/\\u0026/gi,"&").replace(/\\\//g,"/");var a;let i;
const l=new RegExp(`(?:https?:)?\\/\\/[^\\s"'<>\\\\{}]+?\\.(?:${o})(?:\\?[^\\s"'<>\\\\{}]*)?`,"gi");for(;null!==(i=l.exec(r));){let e=i[0];e.startsWith("//")&&(e=location.protocol+e),b(t,e)}
const s=new RegExp(`["'(\\s](\\/[^\\s"'<>\\\\(){}]+?\\.(?:${o})(?:\\?[^\\s"'<>\\\\(){}]*)?)["')\\s]`,"gi");for(;null!==(i=s.exec(r));)b(t,n(i[1]));try{const r=(new DOMParser).parseFromString(e,"text/html");
r.querySelectorAll("video, source, track, a[href]").forEach(e=>{[e.getAttribute("src"),e.getAttribute("data-src"),e.getAttribute("data-url"),e.getAttribute("data-video"),e.getAttribute("data-m3u8"),e.getAttribute("href"),e.src].forEach(e=>{if(!e)return;new RegExp(`\\.(?:${o})(\\?|$)`,"i").test(e)&&b(t,n(e))})});
const a=new RegExp(`(?:https?:)?\\/\\/[^\\s"'<>]+?\\.(?:${o})(?:\\?[^\\s"'<>]*)?`,"i");r.querySelectorAll("*").forEach(e=>{for(const n of e.attributes||[]){const e=n.value||"";if(new RegExp(`\\.(?:${o})`,"i").test(e)){const n=e.match(a);if(n){let e=n[0];e.startsWith("//")&&(e=location.protocol+e),b(t,e)}}}}),
r.querySelectorAll("script").forEach(e=>{const r=(e.textContent||"").replace(/\\u002F/gi,"/").replace(/\\u0026/gi,"&").replace(/\\\//g,"/"),a=new RegExp(`(?:url|source|src|file|videoUrl|playUrl|m3u8|hls|video|media)\\s*[:=]\\s*["']([^"']+?\\.(?:${o})(?:\\?[^"']*)?)["']`,"gi");let i;for(;null!==(i=a.exec(r));)b(t,n(i[1]));const l=new RegExp(`["']((?:https?:)?\\/\\/[^"']+?\\.(?:${o})(?:\\?[^"']*)?)["']`,"gi");for(;null!==(i=l.exec(r));){let e=i[1];e.startsWith("//")&&(e=location.protocol+e),b(t,e)}})}catch(e){console.warn("[57duanju] DOM 解析失败:",e)}return Array.from(t)}function x(t){if(!e.KEEP_QUERY)try{const e=new URL(t);return e.search="",e.toString()}catch{return t}return t}
function _(){if(!e.SNIFF_PERFORMANCE||!e.ENABLE_M3U8)return[];const t=new Set;try{performance.getEntriesByType("resource").forEach(e=>{e&&e.name&&(h(e.name)&&t.add(x(e.name)),/\.(?:m3u8|m3u)(?:\?|#|$)/i.test(e.name)&&t.add(x(e.name)))})}catch(e){console.warn("[57duanju] Performance API 嗅探失败:",e)}return Array.from(t)}
function v(){const e=function(){const e=new Set,t=y(),o=new RegExp(`\\.(?:${t})(?:\\?|#|$)`,"i");try{E(document.documentElement.outerHTML).forEach(t=>e.add(t))}catch(e){console.warn("[57duanju] outerHTML 解析失败:",e)}document.querySelectorAll("video, source, track").forEach(t=>{[t.currentSrc,t.src,t.getAttribute("src"),t.getAttribute("data-src"),t.getAttribute("data-url"),t.getAttribute("data-video"),t.getAttribute("data-m3u8")].forEach(t=>{t&&(t.startsWith("blob:")||t.startsWith("data:")||o.test(t)&&e.add(x(n(t))))})});const r=new RegExp(`(?:https?:)?\\/\\/[^\\s"'<>]+?\\.(?:${t})(?:\\?[^\\s"'<>]*)?`,"i");return document.querySelectorAll("*").forEach(t=>{for(const n of t.attributes||[]){const t=n.value||"";if(!t||t.length>1200)continue;if(!o.test(t))continue;const a=t.match(r);if(a){let t=a[0];t.startsWith("//")&&(t=location.protocol+t),b(e,t)}}}),_().forEach(t=>e.add(t)),Array.from(e)}();if(!e.length)return void alert("当前页面未找到 M3U8 媒体地址。");let t=(document.title||"").trim();t=t.replace(/\s*[-|_·—]\s*57.*$/i,"").trim(),t||(t="当前页面");const o=i(t),r=l(t)||t,a={url:location.href,title:t,dateText:"",timestamp:Date.now(),epInfo:o,baseTitle:r,videos:e},s=document.getElementById("duanju-list"),c=document.getElementById("duanju-skipped"),u=document.getElementById("duanju-preview-box");s&&(s.innerHTML=""),c&&(c.innerHTML=""),u&&(u.style.display="none",u.textContent=""),C([a],[]);O(`✅ 当前页提取完成 · ${e.filter(h).length} M3U8 · Referer 使用 ${location.href}`),GM_setValue("57duanju_current",JSON.stringify([a])),GM_setValue("57duanju_last_result",JSON.stringify({kept:[a],skipped:[]}))}
function w(t,n=""){const o=a(function(e){const t=e.map(e=>(e.baseTitle||"").trim()).filter(Boolean);if(!t.length)return"57duanju";let n=t[0];for(let e=1;e<t.length;e++){let o=0;for(;o<n.length&&o<t[e].length&&n[o]===t[e][o];)o++;if(n=n.slice(0,o).trim(),!n)break}if(n=n.replace(/[\s\-_·,，。.、:：]+$/,""),n&&n.length>=2)return n;const o=new Map;t.forEach(e=>o.set(e,(o.get(e)||0)+1));let r=t[0],a=0;for(const[e,t]of o)t>a&&(r=e,a=t);return r.replace(/[\s\-_·,，。.、:：]*第?\s*\d+(\s*[-–~—至到]\s*\d+)?\s*集?\s*$/,"").trim()||r}(t));let r=`${e.FILENAME_PREFIX?a(e.FILENAME_PREFIX)+" ":""}${o}${e.FILENAME_SUFFIX?" "+a(e.FILENAME_SUFFIX):""}`.trim();if(e.FILENAME_WITH_DATE){const e=new Date;r=`${r} ${e.getFullYear()+String(e.getMonth()+1).padStart(2,"0")+String(e.getDate()).padStart(2,"0")+"_"+String(e.getHours()).padStart(2,"0")+String(e.getMinutes()).padStart(2,"0")}`}return r+(n||"")+e.OUTPUT_EXT}
function $(e){const t=[];for(const n of e){const e=(n.videos||[]).filter(h);if(!e.length)continue;let o=1;const a=n.url||location.href,{start:i=0,end:l=0}=n.epInfo||{},s=i>0&&l>=i,c=n.baseTitle||"";if(1===e.length&&s&&i!==l){const n={url:e[0],seq:o,original:`第${r(i)}-${r(l)}集`,baseTitle:c,referer:a,name:""};n.name=S(n),t.push(n);continue}for(let n=0;n<e.length;n++){const l=s?i+n:0,u={url:e[n],seq:o,original:l>0?`第${r(l)}集`:"",baseTitle:c,referer:a,name:""};u.name=S(u),t.push(u),o++}}return t}function S(t){const n=t.baseTitle||"",o=`第${r(t.seq)}集`,a=t.original||o;switch(e.TXT_NAMING){case"sequential":return n?`${n} ${o}`:o;case"original":return a;default:return n?`${n} ${a}`:a}}
function M(t){const n=e.SAVE_DIR?e.SAVE_DIR.replace(/\\/g,"/"):"",o=location.href;return t.map(t=>{const r=t.name||"video",a=t.referer||o;switch(e.M3U8_TXT_FORMAT){case"n-m3u8dl-re":{const o=[t.url];if(o.push(`--save-name "${r}"`),n&&o.push(`--save-dir "${n}"`),e.EMBED_REFERER&&o.push(`--referer "${a}"`),e.EMBED_USER_AGENT&&o.push(`-H "User-Agent: ${e.USER_AGENT}"`),e.EMBED_COOKIE){const e=u();e&&o.push(`-H "Cookie: ${e}"`)}return e.EMBED_ORIGIN&&o.push(`-H "Origin: ${d()}"`),o.join(" ")}case"url-only":return t.url;default:return f(r,t.url,a)}}).join("\n")}
function T(e,t,n){const r=function(){let e=document.getElementById("duanju-ctxmenu");return e||(e=document.createElement("div"),e.id="duanju-ctxmenu",e.style.cssText="\n                position: fixed; z-index: 2147483647;\n                background: #27272a; color: #e4e4e7;\n                border: 1px solid #3f3f46; border-radius: 6px;\n                padding: 4px 0; min-width: 240px;\n                box-shadow: 0 10px 30px rgba(0,0,0,0.65);\n                font: 12px/1.5 ui-monospace, SFMono-Regular, Menlo, monospace;\n                display: none;\n                user-select: none;\n            ",document.body.appendChild(e),document.addEventListener("click",()=>{e.style.display="none"},!0),document.addEventListener("contextmenu",t=>{t.target.closest("#duanju-ctxmenu")||(e.style.display="none")},!0),document.addEventListener("scroll",()=>{e.style.display="none"},!0),window.addEventListener("blur",()=>{e.style.display="none"}),document.addEventListener("keydown",t=>{"Escape"===t.key&&(e.style.display="none")}),e)}();r.innerHTML=n.map((e,t)=>`\n                <div class="duanju-ctx-item" data-idx="${t}"\n                     style="padding:6px 14px;cursor:pointer;white-space:nowrap;display:flex;align-items:center;gap:6px;">\n                    ${o(e.label)}\n                </div>\n            `).join(""),r.style.display="block",r.style.left="0px",r.style.top="0px";const a=r.getBoundingClientRect();let i=e,l=t;i+a.width>window.innerWidth-4&&(i=window.innerWidth-a.width-8),l+a.height>window.innerHeight-4&&(l=window.innerHeight-a.height-8),i<4&&(i=4),l<4&&(l=4),r.style.left=i+"px",r.style.top=l+"px",r.querySelectorAll(".duanju-ctx-item").forEach(e=>{e.onmouseenter=()=>e.style.background="#3f3f46",e.onmouseleave=()=>e.style.background="transparent",e.onclick=t=>{t.stopPropagation();const o=+e.dataset.idx;try{n[o].onClick()}catch(e){console.error(e)}r.style.display="none"}})}function k(t,n,o){const r=n+".ts";return[{label:"📋 复制 m3u8 地址",onClick:()=>c(t).then(()=>O("✅ 已复制 m3u8 地址"))},{label:"📋 复制文件名",onClick:()=>c(r).then(()=>O("✅ 已复制文件名"))},{label:"📋 复制「文件名|地址」",onClick:()=>c(`${r}|${t}`).then(()=>O("✅ 已复制 文件名|地址"))},{label:"📋 复制 Fluent-M3U8 条目（含 Referer/UA/Cookie/Origin）",onClick:()=>c(f(n,t,o)).then(()=>O("✅ 已复制 Fluent-M3U8 条目"))},{label:"📋 复制 N_m3u8DL-RE 命令（含 Cookie/Origin）",onClick:()=>c(function(t,n,o){const r=e.SAVE_DIR?e.SAVE_DIR.replace(/\\/g,"/"):"",a=[`N_m3u8DL-RE "${t}"`];if(a.push(`--save-name "${n||"video"}"`),r&&a.push(`--save-dir "${r}"`),e.EMBED_REFERER&&a.push(`--referer "${o||location.href}"`),e.EMBED_USER_AGENT&&a.push(`-H "User-Agent: ${e.USER_AGENT}"`),e.EMBED_COOKIE){const e=u();e&&a.push(`-H "Cookie: ${e}"`)}return e.EMBED_ORIGIN&&a.push(`-H "Origin: ${d()}"`),a.join(" ")}
(t,n,o)).then(()=>O("✅ 已复制 N_m3u8DL-RE 命令"))},{label:"📋 复制 ffmpeg 命令",onClick:()=>{const r=u();c(`ffmpeg -headers "${[`Referer: ${o}`,`Origin: ${d()}`,r?`Cookie: ${r}`:""].filter(Boolean).join("\\r\\n")}\\r\\n" -user_agent "${e.USER_AGENT}" -i "${t}" -c copy -bsf:a aac_adtstoasc "${n}.mp4"`).then(()=>O("✅ 已复制 ffmpeg 命令"))}},{label:"🌐 在新标签页打开地址",onClick:()=>{window.open(t,"_blank")}},{label:"📄 打开详情页",onClick:()=>{window.open(o,"_blank")}}]}
let R=!1,j=null,I=null;function A(){let t=document.getElementById("duanju-panel");if(t)return t;var n;t=document.createElement("div"),t.id="duanju-panel",t.style.cssText="position:fixed;top:12px;right:12px;z-index:2147483646;width:780px;max-width:94vw;max-height:90vh;overflow:auto;background:#18181b;color:#e4e4e7;font:12px/1.55 ui-monospace,Menlo,monospace;padding:14px;border-radius:10px;box-shadow:0 12px 48px rgba(0,0,0,0.75);border:1px solid #3f3f46;",t.innerHTML=`\n                <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">\n                    <b style="color:#fff;font-size:13px;">⚡ 57短剧 · Fluent-M3U8 三字段</b>\n                    <button id="duanju-close" style="padding:3px 10px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:4px;">✕</button>\n                </div>\n\n                <div style="margin-bottom:10px;display:flex;align-items:center;flex-wrap:wrap;gap:8px;">\n                    <button id="duanju-start" style="\n                        padding:8px 18px;cursor:pointer;background:#2563eb;color:#fff;\n                        border:none;border-radius:6px;font-weight:bold;font-size:13px;\n                    ">🚀 开始爬取</button>\n                    <button id="duanju-current" style="\n                        padding:8px 18px;cursor:pointer;background:#7c3aed;color:#fff;\n                        border:none;border-radius:6px;font-weight:bold;font-size:13px;\n                    " title="直接提取当前页面上的 M3U8（含 Performance API 嗅探）">🎬 抓取当前页视频</button>\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;">\n                        并发数:\n                        <input id="duanju-concurrency" type="number" min="1" max="30" value="${e.CONCURRENCY}"\n                               style="width:48px;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:2px 5px;font:inherit;">\n                    </label>\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;">\n                        间隔(ms):\n                        <input id="duanju-delay" type="number" min="0" max="5000" step="50" value="${e.WORKER_DELAY}"\n                               style="width:60px;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:2px 5px;font:inherit;">\n                    </label>\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;"\n                           title="勾选后，每条视频的 referer 使用其所在页面 URL">\n                        <input id="duanju-referer" type="checkbox" ${e.EMBED_REFERER?"checked":""}>\n                        Referer\n                    </label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cdnauth" type="checkbox" ${e.EMBED_CDN_AUTH?"checked":""}> x-cdn-auth</label>\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;">\n                        <input id="duanju-ua" type="checkbox" ${e.EMBED_USER_AGENT?"checked":""}>\n                        UA\n                    </label>\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;"\n                           title="启用 m3u8 地址嗅探（含 Performance API）">\n                        <input id="duanju-m3u8" type="checkbox" ${e.ENABLE_M3U8?"checked":""}>\n                        M3U8 嗅探\n                    </label>\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;"\n                           title="把当前页 document.cookie 写入 m3u8 行">\n                        <input id="duanju-cookie" type="checkbox" ${e.EMBED_COOKIE?"checked":""}>\n                        Cookie\n                    </label>\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;"\n                           title="把 location.origin 写入 m3u8 行">\n                        <input id="duanju-origin" type="checkbox" ${e.EMBED_ORIGIN?"checked":""}>\n                        Origin\n                    </label>\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;"\n                           title="从 localStorage/sessionStorage 抓 token 写入 m3u8 行">\n                        <input id="duanju-token" type="checkbox" ${e.EMBED_TOKEN?"checked":""}>\n                        Token\n                    </label>\n                    <span id="duanju-start-hint" style="color:#71717a;font-size:11px;flex-basis:100%;">\n                        点击按钮开始扫描当前列表页\n                    </span>\n                </div>\n\n                <div style="margin-bottom:10px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;flex:1;min-width:280px;">\n                        保存目录:\n                        <input id="duanju-savedir" type="text" value="${e.SAVE_DIR}"\n                               placeholder="E:/Downloads"\n                               style="flex:1;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:4px 8px;font:inherit;">\n                    </label>\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;"\n                           title="m3u8 输出格式">\n                        M3U8 格式:\n                        <select id="duanju-m3u8-format"\n                                style="background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:3px 6px;font:inherit;">\n                            <option value="fluent" ${"fluent"===e.M3U8_TXT_FORMAT?"selected":""}>Fluent-M3U8（多字段）</option>\n                            <option value="n-m3u8dl-re" ${"n-m3u8dl-re"===e.M3U8_TXT_FORMAT?"selected":""}>N_m3u8DL-RE（URL --参数）</option>\n                            <option value="url-only" ${"url-only"===e.M3U8_TXT_FORMAT?"selected":""}>仅 URL</option>\n                        </select>\n                    </label>\n                </div>\n\n                <div style="display:flex;gap:6px;flex-wrap:wrap;margin-bottom:10px;">\n                    <button id="duanju-copy-m3u8" style="padding:6px 16px;cursor:pointer;background:#0891b2;color:#fff;border:none;border-radius:5px;font-weight:bold;font-size:12px;box-shadow:0 0 0 1px #22d3ee inset;">📋 复制 m3u8</button>\n                    <button id="duanju-preview" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">预览</button>\n                </div>\n\n                <div id="duanju-status" style="color:#a1a1aa;margin-bottom:6px;">就绪，等待开始</div>\n                <div id="duanju-progress" style="display:none;margin-bottom:10px;">\n                    <div style="height:6px;background:#27272a;border-radius:3px;overflow:hidden;">\n                        <div id="duanju-progress-bar" style="height:100%;width:0%;background:linear-gradient(90deg,#2563eb,#16a34a);transition:width 0.25s;"></div>\n                    </div>\n                </div>\n                <div id="duanju-summary" style="margin-bottom:10px;color:#a1a1aa;"></div>\n                <div id="duanju-list"></div>\n                <div id="duanju-skipped-title" style="color:#f59e0b;margin:14px 0 6px;display:none;">🗑️ 已跳过的重复条目</div>\n                <div id="duanju-skipped"></div>\n                <pre id="duanju-preview-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:300px;overflow:auto;color:#4ade80;font-size:11px;white-space:pre-wrap;word-break:break-all;"></pre>\n            `,document.body.appendChild(t),(n=t.querySelector("#duanju-list"))&&!n.__duanjuCtxBound&&(n.__duanjuCtxBound=!0,n.addEventListener("contextmenu",e=>{const t=e.target.closest(".duanju-video-row");if(!t)return;e.preventDefault(),e.stopPropagation();const n=t.dataset.videoUrl||"",o=t.dataset.videoName||"video",r=t.dataset.videoReferer||location.href;n&&T(e.clientX,e.clientY,k(n,o,r))})),
e.M3U8_TXT_FORMAT="fluent";try{const e=t.querySelector("#duanju-m3u8-format");if(e){const t=e.closest("label");t?t.style.display="none":e.style.display="none"}}catch(e){}return t.querySelector("#duanju-close").onclick=()=>t.remove(),t.querySelector("#duanju-start").onclick=()=>N(),t.querySelector("#duanju-current").onclick=()=>{try{O("正在扫描当前页面的 M3U8 ..."),setTimeout(()=>{try{v()}catch(e){console.error("[57duanju] 当前页提取失败:",e),O("❌ 当前页提取失败: "+e.message),alert("当前页提取失败: "+e.message)}},0)}catch(e){console.error(e),alert("当前页提取失败: "+e.message)}},t.querySelector("#duanju-referer").onchange=t=>{e.EMBED_REFERER=t.target.checked},t.querySelector("#duanju-ua").onchange=t=>{e.EMBED_USER_AGENT=t.target.checked},t.querySelector("#duanju-m3u8").onchange=t=>{e.ENABLE_M3U8=t.target.checked,O(e.ENABLE_M3U8?"✅ 已启用 M3U8 嗅探":"⏸ 已关闭 M3U8 嗅探")},t.querySelector("#duanju-cookie").onchange=t=>{e.EMBED_COOKIE=t.target.checked,O(e.EMBED_COOKIE?"✅ 已启用 Cookie 写入":"⏸ 已关闭 Cookie 写入")},t.querySelector("#duanju-origin").onchange=n=>{e.EMBED_ORIGIN=n.target.checked,t.querySelector("#duanju-cdnauth").onchange=t=>{e.EMBED_CDN_AUTH=t.target.checked},O(e.EMBED_ORIGIN?"✅ 已启用 Origin 写入":"⏸ 已关闭 Origin 写入")},t.querySelector("#duanju-token").onchange=t=>{e.EMBED_TOKEN=t.target.checked,O(e.EMBED_TOKEN?"✅ 已启用 Token 写入":"⏸ 已关闭 Token 写入")},t.querySelector("#duanju-savedir").oninput=t=>{e.SAVE_DIR=t.target.value.trim()},t.querySelector("#duanju-m3u8-format").onchange=t=>{e.M3U8_TXT_FORMAT=t.target.value;O("✅ m3u8 格式已切换为: "+({fluent:"Fluent-M3U8（多字段）","n-m3u8dl-re":"N_m3u8DL-RE（URL --参数）","url-only":"仅 URL"}[e.M3U8_TXT_FORMAT]||e.M3U8_TXT_FORMAT))},t.querySelector("#duanju-copy-m3u8").onclick=()=>{const e=JSON.parse(GM_getValue("57duanju_current","[]"));if(!e.length)return void alert("还没有爬取结果，请先点击「开始爬取」或「抓取当前页视频」");const t=$(e);t.length?c(M(t)).then(()=>function(e,t,n){const o=document.querySelector(e);if(!o)return;const r=o.textContent;o.textContent=n,setTimeout(()=>o.textContent=t||r,1800)}("#duanju-copy-m3u8","📋 复制 m3u8","✓ 已复制")):alert("没有可导出的 M3U8 地址")},t.querySelector("#duanju-preview").onclick=()=>{const n=t.querySelector("#duanju-preview-box");if("block"===n.style.display)return void(n.style.display="none");const o=JSON.parse(GM_getValue("57duanju_current","[]")),r=w(o,e.M3U8_OUTPUT_SUFFIX),a=M($(o));n.textContent=`[保存目录] ${e.SAVE_DIR}\n[Referer] ${e.EMBED_REFERER?"逐条写入（视频所在页 URL）":"未启用"}\n[M3U8 嗅探] ${e.ENABLE_M3U8?"已启用":"已关闭"}\n[M3U8 格式] ${e.M3U8_TXT_FORMAT}\n[M3U8 字段] ${(e.M3U8_FIELDS||[]).join(e.M3U8_FIELD_SEP||"#")}\n[Cookie] ${e.EMBED_COOKIE?"已启用":"未启用"} · [Origin] ${e.EMBED_ORIGIN?"已启用":"未启用"} · [Token] ${e.EMBED_TOKEN?"已启用":"未启用"}\n\n━━━━━━━━━━ m3u8 (${e.M3U8_TXT_FORMAT}) ━━━━━━━━━━\n[文件名] ${r}\n\n`+(a||"(空)"),n.style.display="block"},t}function O(e){const t=document.getElementById("duanju-status");t&&(t.textContent=e)}function D(e,t){const n=document.getElementById("duanju-progress"),o=document.getElementById("duanju-progress-bar");if(!n||!o)return;n.style.display="block";const r=t>0?Math.round(100*e/t):0;o.style.width=r+"%"}function U(e){const t=document.getElementById("duanju-start"),n=document.getElementById("duanju-current"),o=document.getElementById("duanju-start-hint"),r=document.getElementById("duanju-concurrency"),a=document.getElementById("duanju-delay");t&&(e?(t.disabled=!0,t.textContent="⏳ 爬取中...",t.style.background="#525252",t.style.cursor="not-allowed",n&&(n.disabled=!0,n.style.opacity="0.5",n.style.cursor="not-allowed"),r&&(r.disabled=!0),a&&(a.disabled=!0),o&&(o.textContent="正在并发请求详情页，请勿关闭页面")):(t.disabled=!1,t.textContent="🚀 开始爬取",t.style.background="#2563eb",t.style.cursor="pointer",n&&(n.disabled=!1,n.style.opacity="1",n.style.cursor="pointer"),r&&(r.disabled=!1),a&&(a.disabled=!1),o&&(o.textContent="点击按钮开始扫描当前列表页")))}function C(t,n){const r=document.getElementById("duanju-list"),a=document.getElementById("duanju-panel"),i=document.getElementById("duanju-summary"),l=document.getElementById("duanju-skipped-title"),s=document.getElementById("duanju-skipped");if(!r||!a)return;const c=$(t),u=new Map;c.forEach(e=>u.set(e.url,e));const d=t.length?w(t,e.M3U8_OUTPUT_SUFFIX):"—";let p="";t.forEach((t,n)=>{p+='<div style="margin-bottom:12px;padding-bottom:10px;border-bottom:1px solid #27272a;">';const r=(t.videos||[]).filter(h),a=r.map(e=>u.get(e)?.name||"").filter(Boolean),i=a[0]||t.title;p+=`<div style="color:#fbbf24;font-weight:bold;">[${n+1}] ${o(i)}${a.length>1?` 等 ${a.length} 个`:""}</div>`,p+=`<div style="color:#71717a;font-size:11px;margin:3px 0;">\n                            ${o(t.dateText||"时间未知")} ·\n                            <a href="${o(t.url)}" target="_blank" style="color:#60a5fa;text-decoration:none;">详情页</a>\n                            <span style="color:#22d3ee;margin-left:6px;">↳ Referer: ${o(t.url||location.href)}</span>\n                         </div>`,p+=`<div style="color:#a1a1aa;font-size:11px;margin-bottom:4px;">原: ${o(t.title)}${t.epInfo&&t.epInfo.start?` <span style="color:#f472b6;">[范围 ${t.epInfo.start}-${t.epInfo.end}]</span>`:""}</div>`;r.length&&(p+=`<div style="color:#0891b2;font-size:11px;margin:6px 0 2px;">📡 M3U8 (${o(e.M3U8_TXT_FORMAT)})</div>`,r.forEach(e=>{p+=(e=>{const n=u.get(e),r=n?n.name+".ts":"video.ts",a=n&&n.referer||t.url||location.href;return`<div class="duanju-video-row"\n                                 data-video-url="${o(e)}"\n                                 data-video-name="${o(n?n.name:"video")}"\n                                 data-video-referer="${o(a)}"\n                                 title="右键可复制下载地址"\n                                 style="margin-left:6px;word-break:break-all;cursor:context-menu;padding:2px 4px;border-radius:4px;">\n                            <span style="color:#22d3ee;font-weight:bold;">${o(r)}</span>\n                            <span style="color:#22d3ee;font-size:10px;margin-left:4px;">[M3U8]</span>\n                            <div style="color:#4ade80;margin-left:6px;">${o(e)}</div>\n                         </div>`})(e)})),r.length||(p+=`<div style="color:#f87171;margin-left:6px;">\n                                未找到 M3U8 地址${t.error?" ("+o(t.error)+")":""}\n                             </div>`),p+="</div>"}),r.innerHTML=p;const g=t.reduce((e,t)=>e+(t.videos||[]).filter(h).length,0),f=n?n.length:0,y=$(t);i.innerHTML=`\n                <span style="color:#4ade80;">✓ ${t.length}</span> 保留 ·\n                <span style="color:#f59e0b;">⊘ ${f}</span> 跳过 ·\n                <span style="color:#22d3ee;">${g}</span> M3U8<br>\n                <span style="color:#e4e4e7;">📄 m3u8: </span><span style="color:#22d3ee;">${o(d)}</span>\n                <span style="color:#71717a;">(${y.length} 行 · ${o(e.M3U8_TXT_FORMAT)})</span>\n                ${e.SAVE_DIR?`<br><span style="color:#e4e4e7;">📁 保存到: </span><span style="color:#fbbf24;">${o(e.SAVE_DIR)}</span>`:""}\n                <br><span style="color:#e4e4e7;">🔗 Referer: </span><span style="color:#22d3ee;">逐条写入（视频所在页 URL）</span>\n                <br><span style="color:#a78bfa;">🖱️ 提示: 右键任意视频可复制下载地址/命令</span>\n            `,e.SHOW_SKIPPED&&n&&n.length?(l.style.display="block",s.innerHTML=n.map((e,t)=>`\n                    <div style="margin-bottom:6px;padding:6px 8px;background:#27272a;border-radius:6px;border-left:3px solid #f59e0b;">\n                        <div style="color:#fbbf24;">[${t+1}] ${o(e.title)}</div>\n                        <div style="color:#a1a1aa;font-size:11px;">${o(e.dateText||"时间未知")} · ${o(e.reason||"重复")}\n                            · <a href="${o(e.url)}" target="_blank" style="color:#60a5fa;text-decoration:none;">详情页</a>\n                        </div>\n                    </div>\n                `).join("")):(l.style.display="none",s.innerHTML=""),GM_setValue("57duanju_current",JSON.stringify(t))}
async function N(){if(t)return;if(A(),!L())return O("❌ 当前页面没有可爬取的剧集列表（可尝试「🎬 抓取当前页视频」）"),void alert("当前页面没有找到剧集条目。\n\n如果当前页本身含有视频（如详情页），请点击「🎬 抓取当前页视频」。");const o=document.getElementById("duanju-concurrency"),r=document.getElementById("duanju-delay"),a=document.getElementById("duanju-savedir"),c=Math.max(1,Math.min(30,parseInt(o?.value||e.CONCURRENCY,10)||1)),u=Math.max(0,Math.min(5e3,parseInt(r?.value||e.WORKER_DELAY,10)||0));a&&(e.SAVE_DIR=a.value.trim()),t=!0,U(!0),O(`正在扫描列表页（并发 ${c}）...`);const d=document.getElementById("duanju-list"),p=document.getElementById("duanju-skipped"),g=document.getElementById("duanju-summary"),f=document.getElementById("duanju-preview-box");d&&(d.innerHTML=""),p&&(p.innerHTML=""),g&&(g.innerHTML=""),f&&(f.style.display="none",f.textContent="");try{const t=function(){const t=[],o=new Set;return document.querySelectorAll(e.LINK_SELECTOR).forEach(e=>{const r=e.getAttribute("href");if(!r||o.has(r))return;o.add(r);const a=n(r),c=e.querySelector("h2")||e.querySelector("h3"),u=c?c.textContent.trim():e.textContent.trim();let d="";const p=e.querySelector("div.flex.items-center.flex-wrap.justify-center")||e.querySelector('div[class*="text-xs"]');if(p)for(const e of p.querySelectorAll("span")){const t=e.textContent.trim();if(t&&"·"!==t&&!t.startsWith("·")&&!t.startsWith("#")&&"成人AI短剧"!==t){d=t;break}}t.push({url:a,title:u,dateText:d,timestamp:s(d),epInfo:i(u),baseTitle:l(u)})}),t}
();if(!t.length)return void O("❌ 未找到剧集条目");t.sort((e,t)=>e.timestamp-t.timestamp);const{kept:o,skipped:r}=function(e,t){if("off"===t)return{kept:e,skipped:[]};const n=new Set,o=[],r=[];for(const a of e){const e=a.epInfo?.start||0,i=a.epInfo?.end||0;if(e<=0||i<=0){o.push(a);continue}let l=!1,s=!0;for(let t=e;t<=i;t++)n.has(t)?l=!0:s=!1;let c=!1,u="";if("strict"===t&&l?(c=!0,u=s?`全部集数(${e}-${i})已被覆盖`:`部分集数(${e}-${i})与已爬取重叠`):"loose"===t&&s&&(c=!0,u=`全部集数(${e}-${i})已被覆盖`),c)r.push({...a,reason:u});else{o.push(a);for(let t=e;t<=i;t++)n.add(t)}}return{kept:o,skipped:r}}
(t,e.DEDUPE_MODE);console.log(`[57duanju] 去重：保留 ${o.length}，跳过 ${r.length}`);const a=o.length,d=e.MAX_ITEMS>0?Math.min(e.MAX_ITEMS,a):a;O(`共 ${t.length} 条，去重后爬取 ${d} 条（并发 ${c}）`),D(0,d);const p=new Array(d).fill(null),g=[];for(let e=0;e<d;e++){const t=e,n=o[e];g.push(async()=>{let e=[],o=null,r=n.title,a=n.epInfo,s=n.baseTitle;try{const t=await(c=n.url,new Promise((e,t)=>{GM_xmlhttpRequest({method:"GET",url:c,timeout:2e4,headers:{"User-Agent":navigator.userAgent,Referer:location.origin+"/",Accept:"text/html,application/xhtml+xml,*/*"},onload:n=>{n.status>=200&&n.status<400?e(n.responseText):t(new Error("HTTP "+n.status))},onerror:()=>t(new Error("网络错误")),ontimeout:()=>t(new Error("超时"))})}));e=E(t);const o=m(t);o&&(r=o,a=i(o),s=l(o)||o)}catch(e){o=e.message,console.warn("[57duanju] 请求失败:",n.url,e)}var c;const g={...n,title:r,epInfo:a,baseTitle:s,videos:e,error:o};p[t]=g;const f=e.filter(h).length;var y;return console.log(`[57duanju] ${t+1}/${d} ${r}  (referer=${n.url}) · 范围=${a&&a.start?`${a.start}-${a.end}`:"无"} · M3U8=${f}`),e.length&&e.forEach(e=>console.log("  →",e)),u>0&&await(y=u,new Promise(e=>setTimeout(e,y))),g})}await async function(e,t,n){const o=new Array(e.length);let r=0,a=0;const i=e.length;async function l(){for(;;){const t=r++;if(t>=i)return;try{o[t]=await e[t]()}catch(e){o[t]={__error:e}}finally{a++,n&&n(a,i,t)}}}const s=Math.max(1,Math.min(t,i)),c=[];for(let e=0;e<s;e++)c.push(l());return await Promise.all(c),o}(g,c,(e,t)=>{D(e,t);const n=p.filter(Boolean);!function(e,t){j=e,I=t,R||(R=!0,requestAnimationFrame(()=>{R=!1,j&&C(j,I)}))}(n,r);const o=n.reduce((e,t)=>e+(t.videos||[]).filter(h).length,0);O(`进行中 ${e}/${t} · 并发 ${c} · M3U8=${o}`)});const f=p.filter(Boolean);C(f,r);const y=f.reduce((e,t)=>e+(t.videos||[]).filter(h).length,0);O(`✅ 完成 · ${f.length} 保留 · ${r.length} 跳过 · M3U8=${y}`),GM_setValue("57duanju_last_result",JSON.stringify({kept:f,skipped:r}))}catch(e){console.error("[57duanju] 主流程出错",e),O("❌ 出错: "+e.message)}finally{t=!1,U(!1),function(){const e=document.getElementById("duanju-progress");e&&(e.style.display="none")}()}}
function L(){return document.querySelectorAll(e.LINK_SELECTOR).length>=2}function B(){A();const t=L(),n=function(){if(document.querySelector("video, source"))return!0;const t=y(),n=new RegExp(`\\.(?:${t})(?:\\?|#|$)`,"i"),o=document.querySelectorAll("a[href], [data-src], [data-url], [data-video], [data-m3u8]");for(const e of o)for(const t of e.attributes||[])if(n.test(t.value||""))return!0;return!!(e.ENABLE_M3U8&&e.SNIFF_PERFORMANCE&&_().length)}(),o=document.getElementById("duanju-start-hint"),r=document.getElementById("duanju-start");t||n?!t&&n?(o&&(o.textContent="💡 当前页非列表页，但检测到媒体 → 点击「🎬 抓取当前页视频」"),r&&(r.style.background="#7f1d1d"),O("检测到当前页含媒体，可直接抓取")):t&&n?(o&&(o.textContent="✅ 列表页 + 当前页含媒体 → 两种方式都可使用"),O("就绪，可「开始爬取」或「抓取当前页视频」")):(o&&(o.textContent="点击按钮开始扫描当前列表页"),O("就绪，点击「开始爬取」启动")):(o&&(o.textContent="⚠️ 当前页面似乎不是列表页，请切换到首页/分类页"),r&&(r.style.background="#7f1d1d"),O("就绪（未检测到列表或媒体）"))}GM_registerMenuCommand("🎬 抓取当前页视频（含 m3u8 嗅探）",()=>{A();try{v()}catch(e){console.error(e),alert("当前页提取失败: "+e.message)}}),GM_registerMenuCommand("🚀 打开面板 / 开始爬取",()=>{A(),L()?N():alert("当前页面没有可爬取的剧集列表，可尝试「🎬 抓取当前页视频」")}),"complete"===document.readyState||"interactive"===document.readyState?B():window.addEventListener("DOMContentLoaded",B)}(),
/(?:^|\.)2048ai\.vip$/.test(e)&&function(){if(function(){try{return window.top!==window.self}catch(e){return!0}}())return;
const e=window.setTimeout.bind(window),t=window.setInterval.bind(window),n=window.clearInterval.bind(window),o={EPISODE_WAIT_MS:2e4,// 无广告时单集最长等待
EPISODE_WAIT_AD_MS:26e3,// 有 pre-roll 广告时单集最长等待
EPISODE_POLL_MS:60,SETTLE_MS:800,// 抓到首个 m3u8 后再等多久，收集同集其它清晰度
SETTLE_MAX_MS:2600,// settle 的硬上限
HIDE_PREROLL_AFTER:3e3,// 广告 3s 还没自己消失 → CSS 隐藏（不删节点）
RETRY_ON_TIMEOUT:1,// 单集失败重试次数（0 = 不重试）
SEGMENT_TIMEOUT_MS:1500,SEGMENT_POLL_MS:30,POPUP_AD_INTERVAL:500,POPUP_AD_THROTTLE:200,SKIP_CLICK_INTERVAL_MS:180,// 反复点"跳过广告"的节流
RENDER_EVERY_N:3,RESTORE_ORIGINAL_EP:!0,ACCEL_AD_TIMER:!0,ACCEL_TIMER_MIN:500,ACCEL_TIMER_MAX:1500,ACCEL_TIMER_FAST:30,TXT_NAMING:"title-ep",M3U8_TXT_FORMAT:"fluent",M3U8_FIELDS:["name","url","full-request"],M3U8_FIELD_SEP:"#",OUTPUT_EXT:".txt",M3U8_OUTPUT_SUFFIX:"_m3u8",PAD_WIDTH:2,SAVE_DIR:"E:/Downloads",EMBED_REFERER:!0,EMBED_USER_AGENT:!0,USER_AGENT:navigator.userAgent||"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/154.0.0.0 Safari/537.36",EMBED_COOKIE:!0,EMBED_ORIGIN:!0,EMBED_CDN_AUTH:!1};let r=!1;const a={shouldStop:!1,currentEp:0,currentCrawlEp:0},i=t=>new Promise(n=>e(n,t));
function l(e){return String(null==e?"":e).replace(/[&<>"']/g,e=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[e]))}function s(e){return String(null==e?"":e).replace(/"/g,'\\"')}function c(e){return String(e).padStart(o.PAD_WIDTH,"0")}function u(e){return/\.m3u8(?:\?|#|$)/i.test(e||"")}function d(e,t){if(!e)return"";const n=e.match(/(\d{3,4})[pP](?:\.m3u8|\?|\/|$)/);if(n)return n[1]+"p";const o=e.match(/[_\-/](1080|720|540|480|360)(?:[_\-/.]|$)/);if(o)return o[1]+"p";
const r=e.match(/[_\-/](\d{3,4})k(?:bps)?(?:[_\-/.]|$)/i);return r?r[1]+"k":t>0?"v"+(t+1):""}function p(e){return navigator.clipboard?.writeText?navigator.clipboard.writeText(e):new Promise((t,n)=>{const o=document.createElement("textarea");o.value=e,o.style.cssText="position:fixed;top:-1000px;left:-1000px;opacity:0;",document.body.appendChild(o),o.select();try{document.execCommand("copy"),t()}catch(e){n(e)}document.body.removeChild(o)})}function g(){try{return document.cookie||""}catch{return""}}function f(){return location.origin}
function h(e,t){const n=[];let r=null;try{r=new URL(e||location.href,location.href)}catch(e){}n.push("GET "+(r?r.href:e||"")+" HTTP/1.1"),r&&n.push("Host: "+r.host),n.push("Referer: "+(t||location.href));try{n.push("User-Agent: "+(o.USER_AGENT||navigator.userAgent||""))}catch(e){}try{const e=document.cookie||"";e&&n.push("Cookie: "+e)}catch(e){}try{n.push("Origin: "+location.origin)}catch(e){}
try{if("function"==typeof getFingerprintHeaders){const t=getFingerprintHeaders(e);for(const e in t)null!=t[e]&&""!==t[e]&&n.push(e+": "+t[e])}}catch(e){}
try{if("function"==typeof getCdnAuth){const e=getCdnAuth();e&&e.key&&e.value&&n.push(e.key+": "+e.value)}}catch(e){}return n.join("; ")}function y(e,t,n){const r={name:e||"video",url:t,referer:o.EMBED_REFERER?n||location.href:"",ua:o.EMBED_USER_AGENT?o.USER_AGENT:"",cookie:o.EMBED_COOKIE?g():"","full-request":h(t,n)};return(o.M3U8_FIELDS||["name","url"]).map(e=>null!=r[e]?String(r[e]):"").join(o.M3U8_FIELD_SEP||"#")}
const m=/\/short-dramas\/(\d+)\/episodes\/(\d+)/;function b(e){if(!e)return null;const t=String(e).match(m);return t?{dramaId:t[1],episode:parseInt(t[2],10)}:null}function E(){const e=b(location.pathname);return e?e.dramaId:null}function x(e,t){return location.origin+function(){const e=location.pathname.match(/^(.*?)\/short-dramas\/\d+\/episodes\/\d+/);return e?e[1]:"/media"}()+"/short-dramas/"+e+"/episodes/"+t}
const _={byEp:new Map,onChange:null,dramaId:null};function v(){const e=E();return e&&e!==_.dramaId&&(_.byEp.clear(),_.dramaId=e),e}
!function(){const e=e=>{if(!e||"string"!=typeof e)return;if(!/\.m3u8/i.test(e))return;let t=a.currentCrawlEp;if(!t){const e=b(location.pathname);t=e?e.episode:0}t&&function(e,t){if(!e||!t||"string"!=typeof t)return;if(/^blob:|^data:|^about:|^chrome/i.test(t))return;if(!/\.m3u8(\?|#|$)/i.test(t))return;v();let n=t;try{n=new URL(t,location.href).href}catch(e){}
const o=n.split("#")[0];let r=_.byEp.get(e);r||(r=new Set,_.byEp.set(e,r));for(const e of r)if(e.split("#")[0]===o)return;r.add(o),console.log("[2048ai] ✚ 第"+e+"集 m3u8:",o),_.onChange&&_.onChange()}(t,e)};try{const t=window.fetch;if("function"==typeof t){const n=t.toString(),o=function(){try{const t=arguments[0],n="string"==typeof t?t:t&&t.url;n&&e(n)}catch(e){}return t.apply(this,arguments)};try{o.toString=()=>n}catch(e){}try{Object.defineProperty(o,"name",{value:"fetch",configurable:!0})}catch(e){}window.fetch=o}}catch(e){}try{const t=XMLHttpRequest.prototype.open,n=t.toString(),o=function(n,o){try{o&&e(o)}catch(e){}return t.apply(this,arguments)};try{o.toString=()=>n}catch(e){}XMLHttpRequest.prototype.open=o}catch(e){}try{const t=Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype,"src");if(t&&t.set&&t.configurable){const n=t.set;Object.defineProperty(HTMLMediaElement.prototype,"src",{configurable:!0,enumerable:t.enumerable,get:t.get,set:function(t){try{t&&e(t)}catch(e){}return n.call(this,t)}})}}catch(e){}try{const t=Object.getOwnPropertyDescriptor(HTMLSourceElement.prototype,"src");if(t&&t.set&&t.configurable){const n=t.set;Object.defineProperty(HTMLSourceElement.prototype,"src",{configurable:!0,enumerable:t.enumerable,get:t.get,set:function(t){try{t&&e(t)}catch(e){}return n.call(this,t)}})}}catch(e){}try{const t=Element.prototype.setAttribute,n=t.toString(),o=function(n,o){try{"src"!==n&&"data-src"!==n||"string"!=typeof o||!/\.m3u8/i.test(o)||e(o)}catch(e){}return t.apply(this,arguments)};try{o.toString=()=>n}catch(e){}Element.prototype.setAttribute=o}catch(e){}try{const t=HTMLMediaElement.prototype.play;HTMLMediaElement.prototype.play=function(){try{this.src&&e(this.src),this.currentSrc&&e(this.currentSrc)}catch(e){}return t.apply(this,arguments)}}catch(e){}window.__duanjuScanMedia=function(){try{document.querySelectorAll("video, source").forEach(t=>{const n=t.src||t.getAttribute("src")||t.getAttribute("data-src");n&&e(n)})}catch(e){}},console.log("[2048ai] ✅ Hook 已安装 (v17.12)")}(),
function(){if(!o.ACCEL_AD_TIMER)return;const e=window.setTimeout,t=window.setInterval,n=e.toString(),r=t.toString();
function a(){try{return!!document.querySelector(".v32-preroll")}catch(e){return!1}}function i(e){return"number"==typeof e&&e>=o.ACCEL_TIMER_MIN&&e<=o.ACCEL_TIMER_MAX}const l=function(t,n){try{if(i(n)&&a())return e.call(this,t,o.ACCEL_TIMER_FAST)}catch(e){}return e.apply(this,arguments)};try{l.toString=()=>n}catch(e){}window.setTimeout=l;const s=function(e,n){try{if(i(n)&&a())return t.call(this,e,o.ACCEL_TIMER_FAST)}catch(e){}return t.apply(this,arguments)};try{s.toString=()=>r}catch(e){}window.setInterval=s,console.log("[2048ai] ⏩ 广告倒计时加速已启用 (v17.12)")}();
const w="duanju-ad-hidden";function $(e,t){if(!e||1!==e.nodeType)return!1;try{if(e.classList.contains(w))return!1}catch(e){return!1}!function(){if(!document.getElementById("duanju-ad-style"))try{const e=document.createElement("style");e.id="duanju-ad-style",e.textContent="."+w+"{display:none!important;visibility:hidden!important;pointer-events:none!important;}",(document.head||document.documentElement).appendChild(e)}catch(e){}}();try{e.classList.add(w)}catch(e){return!1}try{e.setAttribute("data-duanju-hidden",t||"ad")}catch(e){}return!0}function S(e){if(!e)return;const t={bubbles:!0,cancelable:!0,view:window};try{e.dispatchEvent(new PointerEvent("pointerdown",t))}catch(e){}try{e.dispatchEvent(new MouseEvent("mousedown",t))}catch(e){}try{e.dispatchEvent(new PointerEvent("pointerup",t))}catch(e){}try{e.dispatchEvent(new MouseEvent("mouseup",t))}catch(e){}try{e.click()}catch(e){}}function M(e){if(!e)return!1;try{e.removeAttribute("disabled")}catch(e){}try{e.disabled=!1}catch(e){}try{e.style.pointerEvents="auto"}catch(e){}try{e.classList.remove("disabled","is-disabled")}catch(e){}let t=0,n=0;try{const o=e.getBoundingClientRect();t=o.left+o.width/2,n=o.top+o.height/2}catch(e){}const o={bubbles:!0,cancelable:!0,view:window,clientX:t,clientY:n,screenX:t,screenY:n};try{if("undefined"!=typeof Touch){const o=new Touch({identifier:Date.now(),target:e,clientX:t,clientY:n,pageX:t,pageY:n,screenX:t,screenY:n});e.dispatchEvent(new TouchEvent("touchstart",{bubbles:!0,cancelable:!0,touches:[o],targetTouches:[o],changedTouches:[o]})),e.dispatchEvent(new TouchEvent("touchend",{bubbles:!0,cancelable:!0,touches:[],targetTouches:[],changedTouches:[o]}))}}catch(e){}try{e.dispatchEvent(new PointerEvent("pointerdown",{...o,pointerId:1,pointerType:"touch",isPrimary:!0,button:0,buttons:1}))}catch(e){}try{e.dispatchEvent(new PointerEvent("pointerup",{...o,pointerId:1,pointerType:"touch",isPrimary:!0,button:0,buttons:0}))}catch(e){}try{e.dispatchEvent(new MouseEvent("mousedown",{...o,button:0,buttons:1}))}catch(e){}try{e.dispatchEvent(new MouseEvent("mouseup",{...o,button:0,buttons:0}))}catch(e){}try{e.dispatchEvent(new MouseEvent("click",{...o,button:0,buttons:0}))}catch(e){}try{e.click()}catch(e){}try{"function"==typeof e.onclick&&e.onclick(new MouseEvent("click",{...o,button:0}))}catch(e){}return!0}const T=new WeakSet;function k(){const e=document.querySelector(".v32-preroll");if(!e)return!1;let t=!1;const n=[e];try{e.querySelectorAll("*").forEach(e=>n.push(e))}catch(e){}
try{const e=document.querySelector(".portrait-video-player");e&&n.push(e)}catch(e){}for(const e of n){let n=null;try{n=e.__vueParentComponent||e.__vue__||null}catch(e){}if(!n)continue;if(T.has(n))continue;const o=[];try{n.setupState&&o.push(["setup",n.setupState])}catch(e){}try{n.ctx&&o.push(["ctx",n.ctx])}catch(e){}try{n.proxy&&o.push(["proxy",n.proxy])}catch(e){}for(const[e,n]of o){let e=[];try{e=Object.keys(n)}catch(e){continue}for(const o of e){if("string"!=typeof o||o.startsWith("_"))continue;let e;try{e=n[o]}catch(e){continue}if("function"!=typeof e&&(/preroll/i.test(o)&&!1!==e))try{n[o]=!1,t=!0}catch(e){}}}try{const e=n.$options&&n.$options.methods||{};for(const o of Object.keys(e))if(/skip.*ad|close.*ad|hide.*ad|dismiss|finish.*ad|skipPreroll|closePreroll/i.test(o))try{e[o].call(n.proxy||n),t=!0}catch(e){}}catch(e){}t&&T.add(n)}return t}
function R(e){const t=document.querySelector(".v32-preroll");if(!t)return!1;
try{const e=t.querySelector('.v32-preroll__skip, [class*="preroll"] [class*="skip"]');e&&M(e)}catch(e){}try{k()}catch(e){}if(!e)return!1;
const n=$(t,"preroll");
try{document.querySelectorAll(".portrait-video-player.is-media-hidden").forEach(e=>{try{e.classList.remove("is-media-hidden")}catch(e){}})}catch(e){}
try{document.querySelectorAll("video").forEach(e=>{try{if(e.paused&&(e.src||e.currentSrc)){const t=e.play();t&&t.catch&&t.catch(()=>{})}}catch(e){}})}catch(e){}return n&&console.log("[2048ai] 🙈 pre-roll 已 CSS 隐藏（节点保留，Vue 不会崩）"),n}
const j=['[data-testid="short-drama-countdown-ad"]','[data-testid*="countdown-ad"]','[class*="countdown-ad"]','[class*="floating-icon-ad"]','[class*="home-bottom-popup"]','[class*="return-home-modal"]','aside[aria-label*="推广"]','aside[aria-label*="广告"]','[aria-label*="推广入口"]','[aria-label*="广告入口"]','[class*="v32-placement"]'],I=['[class*="popup-ad"]','[class*="ad-popup"]','[class*="ad-modal"]','[class*="ad-overlay"]','[class*="ad-banner"]','[class*="ad-wrapper"]','[id*="ad-popup"]','[id*="ad-modal"]','[id*="ad-overlay"]','[data-testid*="ad-modal"]','[data-testid*="ad-popup"]','[data-testid*="ad-overlay"]'],A=["#duanju-panel","#duanju-ctxmenu",".video-js",".portrait-video-player",".short-drama-player-view__titlebar",".episode-selector","header","nav","footer",".v32-preroll"];function O(){let e=0;const t=t=>{if(t){try{if(t.closest(".v32-preroll"))return}catch(e){}(function(e){if(!e)return!0;for(const t of A)try{if(e.closest(t))return!0}catch(e){}return!1})(t)||$(t,"popup")&&e++}};for(const e of j)try{document.querySelectorAll(e).forEach(t)}catch(e){}for(const e of I)try{document.querySelectorAll(e).forEach(t)}catch(e){}return e>0&&console.log("[2048ai] 🧹 隐藏 "+e+" 个弹窗广告元素"),e}let D=null,U=null,C=!1;function N(){C||(C=!0,e(()=>{C=!1,O()},o.POPUP_AD_THROTTLE||200))}
const L=/[\s·\-–—|（(]*第\s*[0-9零〇一二三四五六七八九十百千]+\s*[集话期]/u;function B(e){let t=String(e||"").replace(/\s+/g," ").trim();return t?(
t=t.replace(/^2048\s*(?:原创)?\s*(?:短剧|巨作|剧场|ai)?\s*[-–—:：|]\s*/i,""),
t=t.replace(/[\s·\-–—|:：]*第\s*[0-9零〇一二三四五六七八九十百千]+\s*[集话期][\s\S]*$/u,""),
t=t.replace(/[\s·\-–—|:：,，。.、]+$/u,"").trim(),t):""}function F(){try{const e=document.querySelector('[data-testid="player-title"]');if(e&&e.textContent){const t=B(e.textContent.split(L)[0]);if(t)return t}}catch(e){}try{const e=document.querySelector('[data-testid^="episode-"]');if(e&&e.title){const t=B(e.title.split(L)[0]);if(t)return t}}catch(e){}try{return B((document.title||"").replace(/\s*[-|_·—]\s*2048ai[\s\S]*$/i,""))}catch(e){return""}}function P(){const e=new Set;try{document.querySelectorAll('[data-testid^="episode-"]').forEach(t=>{const n=(t.getAttribute("data-testid")||"").match(/episode-(\d+)/);n&&e.add(parseInt(n[1],10))})}catch(e){}return e}function q(){try{return Array.from(document.querySelectorAll('[data-testid^="segment-"]'))}catch(e){return[]}}function G(e){const t=String(e||"").match(/segment-(\d+)-(\d+)/);return t?{start:parseInt(t[1],10),end:parseInt(t[2],10)}:null}function H(e){return document.querySelector(`[data-testid="episode-${e}"]`)}async function z(e){let t=H(e);if(t)return t;const n=q();for(const r of n){const n=G(r.getAttribute("data-testid"));if(!n||e<n.start||e>n.end)continue;
r.classList.contains("active")||S(r);const l=Date.now()+o.SEGMENT_TIMEOUT_MS;for(;Date.now()<l;){if(a.shouldStop)return null;if(t=H(e),t)return t;await i(o.SEGMENT_POLL_MS)}}return null}function X(e,t,n){const o=
function(){let e=document.getElementById("duanju-ctxmenu");return e||(e=document.createElement("div"),e.id="duanju-ctxmenu",e.style.cssText="position:fixed;z-index:2147483647;background:#27272a;color:#e4e4e7;border:1px solid #3f3f46;border-radius:6px;padding:4px 0;min-width:240px;box-shadow:0 10px 30px rgba(0,0,0,0.65);font:12px/1.5 ui-monospace,SFMono-Regular,Menlo,monospace;display:none;user-select:none;",document.body.appendChild(e),document.addEventListener("click",()=>{e.style.display="none"},!0),document.addEventListener("contextmenu",t=>{t.target.closest("#duanju-ctxmenu")||(e.style.display="none")},!0),document.addEventListener("scroll",()=>{e.style.display="none"},!0),window.addEventListener("blur",()=>{e.style.display="none"}),document.addEventListener("keydown",t=>{"Escape"===t.key&&(e.style.display="none")}),e)}();o.innerHTML=n.map((e,t)=>`<div class="duanju-ctx-item" data-idx="${t}" style="padding:6px 14px;cursor:pointer;white-space:nowrap;">${l(e.label)}</div>`).join(""),o.style.display="block",o.style.left="0px",o.style.top="0px";const r=o.getBoundingClientRect();let a=e,i=t;a+r.width>window.innerWidth-4&&(a=window.innerWidth-r.width-8),i+r.height>window.innerHeight-4&&(i=window.innerHeight-r.height-8),a<4&&(a=4),i<4&&(i=4),o.style.left=a+"px",o.style.top=i+"px",o.querySelectorAll(".duanju-ctx-item").forEach(e=>{e.onmouseenter=()=>e.style.background="#3f3f46",e.onmouseleave=()=>e.style.background="transparent",e.onclick=t=>{t.stopPropagation();const r=+e.dataset.idx;try{n[r].onClick()}catch(e){console.error(e)}o.style.display="none"}})}function V(e,t,n){const r=t+".ts";return[{label:"📋 复制 m3u8 地址",onClick:()=>p(e).then(()=>ne("✅ 已复制 m3u8 地址"))},{label:"📋 复制文件名",onClick:()=>p(r).then(()=>ne("✅ 已复制文件名"))},{label:"📋 复制「文件名|地址」",onClick:()=>p(`${r}|${e}`).then(()=>ne("✅ 已复制"))},{label:"📋 复制 Fluent-M3U8 条目",onClick:()=>p(y(t,e,n)).then(()=>ne("✅ 已复制"))},{label:"📋 复制 N_m3u8DL-RE 命令",onClick:()=>p(
function(e,t,n){const r=o.SAVE_DIR?o.SAVE_DIR.replace(/\\/g,"/"):"",a=[`N_m3u8DL-RE "${s(e)}"`];if(a.push(`--save-name "${s(t||"video")}"`),r&&a.push(`--save-dir "${s(r)}"`),o.EMBED_REFERER&&a.push(`--referer "${s(n||location.href)}"`),o.EMBED_USER_AGENT&&a.push(`-H "User-Agent: ${s(o.USER_AGENT)}"`),o.EMBED_COOKIE){const e=g();e&&a.push(`-H "Cookie: ${s(e)}"`)}return o.EMBED_ORIGIN&&a.push(`-H "Origin: ${s(f())}"`),a.join(" ")}(e,t,n)).then(()=>ne("✅ 已复制"))},{label:"🌐 在新标签页打开",onClick:()=>{window.open(e,"_blank")}}]}
let W=[],K=null;function Y(){return W}function J(t,n){if(W=t||[],n){K&&(clearTimeout(K),K=null);try{GM_setValue("2048ai_current",JSON.stringify(W))}catch(e){}}else K||(K=e(()=>{K=null;try{GM_setValue("2048ai_current",JSON.stringify(W))}catch(e){}},800))}
let Q=!1,Z=null;function ee(e){Z=e,Q||(Q=!0,requestAnimationFrame(()=>{Q=!1,Z&&ue(Z)}))}function te(){let t=document.getElementById("duanju-panel");if(t)return t;var n;t=document.createElement("div"),t.id="duanju-panel",t.style.cssText="position:fixed;top:12px;right:12px;z-index:2147483646;width:780px;max-width:94vw;max-height:90vh;overflow:auto;background:#18181b;color:#e4e4e7;font:12px/1.55 ui-monospace,Menlo,monospace;padding:14px;border-radius:10px;box-shadow:0 12px 48px rgba(0,0,0,0.75);border:1px solid #3f3f46;",t.innerHTML=`\n                <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">\n                    <b style="color:#fff;font-size:13px;">⚡ 2048短剧 · Fluent-M3U8 三字段</b>\n                    <button id="duanju-close" style="padding:3px 10px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:4px;">✕</button>\n                </div>\n                <div style="margin-bottom:10px;display:flex;align-items:center;flex-wrap:wrap;gap:8px;">\n                    <button id="duanju-start" style="padding:8px 18px;cursor:pointer;background:#2563eb;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🚀 开始爬取</button>\n                    <button id="duanju-current" style="padding:8px 18px;cursor:pointer;background:#7c3aed;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🎬 抓取当前页</button>\n                    <button id="duanju-stop" style="padding:8px 12px;cursor:pointer;background:#dc2626;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;display:none;">⏹ 停止</button>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-referer" type="checkbox" ${o.EMBED_REFERER?"checked":""}> Referer</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cdnauth" type="checkbox" ${o.EMBED_CDN_AUTH?"checked":""}> x-cdn-auth</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-ua" type="checkbox" ${o.EMBED_USER_AGENT?"checked":""}> UA</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cookie" type="checkbox" ${o.EMBED_COOKIE?"checked":""}> Cookie</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-origin" type="checkbox" ${o.EMBED_ORIGIN?"checked":""}> Origin</label>\n                    <span id="duanju-start-hint" style="color:#71717a;font-size:11px;flex-basis:100%;">就绪，等待开始</span>\n                </div>\n                <div style="margin-bottom:10px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;flex:1;min-width:280px;">保存目录:\n                        <input id="duanju-savedir" type="text" value="${o.SAVE_DIR}" style="flex:1;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:4px 8px;font:inherit;">\n                    </label>\n                    <label style="color:#a1a1aa;font-size:11px;">M3U8 格式:\n                        <select id="duanju-m3u8-format" style="background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:3px 6px;font:inherit;">\n                            <option value="fluent" ${"fluent"===o.M3U8_TXT_FORMAT?"selected":""}>Fluent-M3U8</option>\n                            <option value="n-m3u8dl-re" ${"n-m3u8dl-re"===o.M3U8_TXT_FORMAT?"selected":""}>N_m3u8DL-RE</option>\n                            <option value="url-only" ${"url-only"===o.M3U8_TXT_FORMAT?"selected":""}>仅 URL</option>\n                        </select>\n                    </label>\n                </div>\n                <div style="display:flex;gap:6px;flex-wrap:wrap;margin-bottom:10px;">\n                    <button id="duanju-copy-m3u8" style="padding:6px 16px;cursor:pointer;background:#0891b2;color:#fff;border:none;border-radius:5px;font-weight:bold;font-size:12px;">📋 复制 m3u8</button>\n                    <button id="duanju-preview" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">预览</button>\n                </div>\n                <div id="duanju-status" style="color:#a1a1aa;margin-bottom:6px;">就绪，等待开始</div>\n                <div id="duanju-progress" style="display:none;margin-bottom:10px;">\n                    <div style="height:6px;background:#27272a;border-radius:3px;overflow:hidden;">\n                        <div id="duanju-progress-bar" style="height:100%;width:0%;background:linear-gradient(90deg,#2563eb,#16a34a);transition:width 0.15s;"></div>\n                    </div>\n                </div>\n                <div id="duanju-summary" style="margin-bottom:10px;color:#a1a1aa;"></div>\n                <div id="duanju-list"></div>\n                <pre id="duanju-preview-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:300px;overflow:auto;color:#4ade80;font-size:11px;white-space:pre-wrap;word-break:break-all;"></pre>\n            `,document.body.appendChild(t),(n=t.querySelector("#duanju-list"))&&!n.__duanjuCtxBound&&(n.__duanjuCtxBound=!0,n.addEventListener("contextmenu",e=>{const t=e.target.closest(".duanju-video-row");if(!t)return;e.preventDefault(),e.stopPropagation();const n=t.dataset.videoUrl||"",o=t.dataset.videoName||"video",r=t.dataset.videoReferer||location.href;n&&X(e.clientX,e.clientY,V(n,o,r))})),
o.M3U8_TXT_FORMAT="fluent";try{const e=t.querySelector("#duanju-m3u8-format");if(e){const t=e.closest("label");t?t.style.display="none":e.style.display="none"}}catch(e){}return re(),t.querySelector("#duanju-close").onclick=()=>t.remove(),t.querySelector("#duanju-start").onclick=()=>ge(),t.querySelector("#duanju-stop").onclick=()=>{a.shouldStop=!0,ne("⏹ 已请求停止，等待当前集完成...")},t.querySelector("#duanju-current").onclick=()=>{e(()=>{try{fe()}catch(e){ne("❌ "+e.message)}},0)},t.querySelector("#duanju-referer").onchange=e=>{o.EMBED_REFERER=e.target.checked},t.querySelector("#duanju-ua").onchange=e=>{o.EMBED_USER_AGENT=e.target.checked},t.querySelector("#duanju-cookie").onchange=e=>{o.EMBED_COOKIE=e.target.checked},t.querySelector("#duanju-origin").onchange=e=>{o.EMBED_ORIGIN=e.target.checked,t.querySelector("#duanju-cdnauth").onchange=e=>{o.EMBED_CDN_AUTH=e.target.checked}},t.querySelector("#duanju-savedir").oninput=e=>{o.SAVE_DIR=e.target.value.trim()},t.querySelector("#duanju-m3u8-format").onchange=e=>{o.M3U8_TXT_FORMAT=e.target.value,ne("✅ 格式已切换: "+o.M3U8_TXT_FORMAT)},t.querySelector("#duanju-copy-m3u8").onclick=()=>{const e=Y();if(!e.length)return void alert("还没有爬取结果");const t=se(e);t.length?p(ce(t)).then(()=>ne("✅ 已复制")):alert("没有可导出的 m3u8 地址")},t.querySelector("#duanju-preview").onclick=()=>{const e=t.querySelector("#duanju-preview-box");if("block"===e.style.display)return void(e.style.display="none");const n=Y(),r=ie(n,o.M3U8_OUTPUT_SUFFIX),a=ce(se(n));e.textContent=`[保存目录] ${o.SAVE_DIR}\n[M3U8 格式] ${o.M3U8_TXT_FORMAT}\n\n━━━ ${r} ━━━\n\n`+(a||"(空)"),e.style.display="block"},t}function ne(e){const t=document.getElementById("duanju-status");t&&(t.textContent=e)}function oe(e,t){const n=document.getElementById("duanju-progress"),o=document.getElementById("duanju-progress-bar");n&&o&&(n.style.display="block",o.style.width=(t>0?Math.round(100*e/t):0)+"%")}function re(){const e=document.getElementById("duanju-progress");e&&(e.style.display="none")}function ae(e){const t=document.getElementById("duanju-start"),n=document.getElementById("duanju-current"),o=document.getElementById("duanju-stop"),r=document.getElementById("duanju-start-hint");t&&(e?(t.disabled=!0,t.textContent="⏳ 爬取中...",t.style.background="#525252",n&&(n.disabled=!0,n.style.opacity="0.5"),o&&(o.style.display="inline-block"),r&&(r.textContent="自动切换集数中，页面会跟随刷新，请勿手动操作")):(t.disabled=!1,t.textContent="🚀 开始爬取",t.style.background="#2563eb",n&&(n.disabled=!1,n.style.opacity="1"),o&&(o.style.display="none"),r&&(r.textContent="点击按钮开始扫描当前列表页"),re()))}
function ie(e,t=""){const n=function(e){if(!e)return"untitled";let t=String(e).replace(/[<>:"/\\|?*\x00-\x1F]/g,"_").replace(/\s+/g," ").replace(/^[\s.]+|[\s.]+$/g,"").trim();return/^(CON|PRN|AUX|NUL|COM\d|LPT\d)$/i.test(t)&&(t="_"+t),t.length>80&&(t=t.slice(0,80).trim()),t||"untitled"}(function(e){const t=e.map(e=>(e.baseTitle||"").trim()).filter(Boolean);if(!t.length)return"2048ai短剧";let n=t[0];for(let e=1;e<t.length;e++){let o=0;for(;o<n.length&&o<t[e].length&&n[o]===t[e][o];)o++;if(n=n.slice(0,o).trim(),!n)break}return n=n.replace(/[\s\-_·,，。.、:：]+$/,""),n&&n.length>=2?n:t[0]}(e));return n+(t||"")+o.OUTPUT_EXT}function le(e){const t=e.baseTitle||"",n=`第${c(e.seq)}集`,o=e.original||n;return t?`${t} ${o}`:o}function se(e){const t=[],n=new Set;for(const o of e){const e=(o.videos||[]).filter(u);if(!e.length)continue;const r=o.url||location.href,{start:a=0,end:i=0}=o.epInfo||{},l=a>0&&i>=a,s=l&&a===i,p=o.baseTitle||"";for(let o=0;o<e.length;o++){let i=0,u="";s&&e.length>1?(i=a,u=d(e[o],o),u&&(u="_"+u)):l&&(i=a+o);const g=i>0?`第${c(i)}集${u}`:"",f={url:e[o],seq:i>0?i:o+1,original:g,baseTitle:p,referer:r,name:""};f.name=le(f);const h=f.url+"#"+f.name;n.has(h)||(n.add(h),t.push(f))}}return t}function ce(e){const t=o.SAVE_DIR?o.SAVE_DIR.replace(/\\/g,"/"):"",n=location.href;return e.map(e=>{const r=e.name||"video",a=e.referer||n;switch(o.M3U8_TXT_FORMAT){case"n-m3u8dl-re":{const n=[e.url];if(n.push(`--save-name "${s(r)}"`),t&&n.push(`--save-dir "${s(t)}"`),o.EMBED_REFERER&&n.push(`--referer "${s(a)}"`),o.EMBED_USER_AGENT&&n.push(`-H "User-Agent: ${s(o.USER_AGENT)}"`),o.EMBED_COOKIE){const e=g();e&&n.push(`-H "Cookie: ${s(e)}"`)}return o.EMBED_ORIGIN&&n.push(`-H "Origin: ${s(f())}"`),n.join(" ")}case"url-only":return e.url;default:return y(r,e.url,a)}}).join("\n")}
function ue(e){const t=document.getElementById("duanju-list"),n=document.getElementById("duanju-summary");if(!t)return;const r=se(e),a=new Map;r.forEach(e=>{a.has(e.url)||a.set(e.url,e)});const i=e.length?ie(e,o.M3U8_OUTPUT_SUFFIX):"—";let s="";e.forEach((e,t)=>{s+='<div style="margin-bottom:12px;padding-bottom:10px;border-bottom:1px solid #27272a;">';const n=(e.videos||[]).filter(u),o=n.map(e=>a.get(e)?.name||"").filter(Boolean)[0]||e.title,r=n.length?"✅":"⏳";s+=`<div style="color:#fbbf24;font-weight:bold;">${r} [${t+1}] ${l(o)}</div>`;n.length?n.forEach(t=>{s+=(t=>{const n=a.get(t),o=n?n.name+".ts":"video.ts",r=n&&n.referer||e.url||location.href;return`<div class="duanju-video-row" data-video-url="${l(t)}" data-video-name="${l(n?n.name:"video")}" data-video-referer="${l(r)}" style="margin-left:6px;word-break:break-all;cursor:context-menu;padding:2px 4px;">\n                        <span style="color:#22d3ee;font-weight:bold;">${l(o)}</span>\n                        <div style="color:#4ade80;margin-left:6px;">${l(t)}</div>\n                    </div>`})(t)}):s+='<div style="color:#71717a;margin-left:6px;font-size:11px;">等待抓取…</div>',s+="</div>"}),t.innerHTML=s;const c=e.reduce((e,t)=>e+(t.videos||[]).filter(u).length,0),d=e.filter(e=>(e.videos||[]).filter(u).length>0).length,p=se(e);n.innerHTML=`\n                <span style="color:#4ade80;">✓ ${d}/${e.length}</span> 集抓到 ·\n                <span style="color:#22d3ee;">${c}</span> 条<br>\n                <span style="color:#e4e4e7;">📄 文件名: </span><span style="color:#22d3ee;">${l(i)}</span>\n                <span style="color:#71717a;">(${p.length} 行 · ${l(o.M3U8_TXT_FORMAT)})</span>\n            `,
W=Array.isArray(e)?e:[]}
function de(e,t,n,r){oe(e,t);let a=0;if(e%o.RENDER_EVERY_N===0||e>t-3){const e=Array.from(n.values()).map(e=>{const t=_.byEp.get(e.epInfo.start);return{...e,videos:t?Array.from(t):[]}});a=e.reduce((e,t)=>e+t.videos.length,0),ee(e)}else for(const e of n.values()){const t=_.byEp.get(e.epInfo.start);t&&(a+=t.size)}const i=((performance.now()-r)/1e3).toFixed(1);ne(`⚡ ${e}/${t} · M3U8=${a} · ${i}s (${e>0?(i/e).toFixed(2):"0"}s/集)`)}
async function pe(e,t){a.currentCrawlEp=e,S(t);const n=!!document.querySelector(".v32-preroll")?o.EPISODE_WAIT_AD_MS:o.EPISODE_WAIT_MS,r=
await async function(e,t){const n=Date.now(),r=n+t,l=n+o.HIDE_PREROLL_AFTER;let s=!1,c=0,u=0,d=0,p=0;for(;Date.now()<r;){if(a.shouldStop)return!1;try{window.__duanjuScanMedia&&window.__duanjuScanMedia()}catch(e){}const t=_.byEp.get(e),n=t?t.size:0;if(n>0){const e=Date.now();
if(c||(c=e,u=n,d=e),n!==u&&(u=n,d=e),e-d>=o.SETTLE_MS||e-c>=o.SETTLE_MAX_MS)return R(!0),!0}const r=Date.now();if(r-p>=o.SKIP_CLICK_INTERVAL_MS){p=r;try{const e=document.querySelector(".v32-preroll__skip");e&&M(e)}catch(e){}try{k()}catch(e){}}!s&&Date.now()>=l&&(s=!0,document.querySelector(".v32-preroll")&&(console.log("[2048ai] ⏳ 第"+e+"集广告 "+o.HIDE_PREROLL_AFTER/1e3+"s 未消失 → CSS 隐藏（保留节点，继续点跳过）"),R(!0))),await i(o.EPISODE_POLL_MS)}
try{const t=document.querySelector(".v32-preroll"),n=!!document.querySelector("video"),o=!!document.querySelector(".portrait-video-player.is-media-hidden"),r=document.querySelector("video"),a=r&&(r.src||r.currentSrc)||"";console.log("[2048ai] ⏱ 第"+e+"集超时 | pre="+!!t+" preHidden="+(t?t.classList.contains(w):"-")+" video="+n+" mediaHidden="+o+" src="+(a?a.slice(0,80):"(无)"))}catch(e){}return!1}(e,n);return a.currentCrawlEp=0,r}
async function ge(){if(r)return;te();const e=E();if(!e)return void ne("❌ 当前页面不是剧集页");ne("正在采集全部集数...");const t=await async function(){const e=new Set;P().forEach(t=>e.add(t));const t=q();if(t.length<=1)return Array.from(e).sort((e,t)=>e-t);console.log("[2048ai] 检测到 "+t.length+" 个分段，开始遍历");for(const n of t){if(a.shouldStop)break;const t=G(n.getAttribute("data-testid"));if(!t)continue;let r=!0;for(let n=t.start;n<=t.end;n++)if(!e.has(n)){r=!1;break}if(r)continue;
n.classList.contains("active")||S(n);const l=Date.now()+o.SEGMENT_TIMEOUT_MS;for(;Date.now()<l&&!a.shouldStop;){const n=P();if(n.has(t.start)){n.forEach(t=>e.add(t));break}await i(o.SEGMENT_POLL_MS)}}return Array.from(e).sort((e,t)=>e-t)}();if(!t.length)return void ne("❌ 未找到剧集列表");const n=F()||"短剧"+e,l=function(){const e=b(location.pathname);return e?e.episode:0}();r=!0,a.shouldStop=!1,ae(!0),console.log("[2048ai] 🚀 启动 SPA 导航模式 | "+n+" | ID="+e+" | "+t.length+" 集"),_.byEp.clear(),_.dramaId=e;const s=document.getElementById("duanju-list");s&&(s.innerHTML="");const c=document.getElementById("duanju-summary");c&&(c.innerHTML="");const u=document.getElementById("duanju-preview-box");u&&(u.style.display="none",u.textContent=""),oe(0,t.length);const d=performance.now(),p=new Map;t.forEach(t=>{p.set(t,{url:x(e,t),title:`第${t}集`,dateText:"",timestamp:t,epInfo:{start:t,end:t},baseTitle:n,videos:[]})});for(let e=0;e<t.length;e++){const n=t[e];if(a.shouldStop){console.log("[2048ai] ⏹ 已停止，中断于第"+n+"集");break}const r=performance.now(),l=_.byEp.get(n);if(l&&l.size>0){console.log("[2048ai] 第"+n+"集已有，跳过"),de(e+1,t.length,p,d);continue}let s=await z(n);if(!s){console.log("[2048ai] ⚠️ 未找到第"+n+"集按钮"),de(e+1,t.length,p,d);continue}let c=await pe(n,s);
for(let e=0;!c&&e<o.RETRY_ON_TIMEOUT&&!a.shouldStop&&(console.log("[2048ai] 🔁 第"+n+"集重试 ("+(e+1)+"/"+o.RETRY_ON_TIMEOUT+")"),await i(500),s=H(n)||await z(n),s);e++)c=await pe(n,s);const u=((performance.now()-r)/1e3).toFixed(2);if(c){const e=(_.byEp.get(n)||new Set).size;console.log("[2048ai] ✅ 第"+n+"集 ("+e+" 个, "+u+"s)")}else console.log("[2048ai] ⚠️ 第"+n+"集超时 ("+u+"s)");de(e+1,t.length,p,d)}const g=Array.from(p.values()).map(e=>{const t=_.byEp.get(e.epInfo.start);return{...e,videos:t?Array.from(t):[]}});ue(g),J(g,!0);try{GM_setValue("2048ai_last_result",JSON.stringify(g))}catch(e){}if(o.RESTORE_ORIGINAL_EP&&!a.shouldStop&&l){const e=await z(l);e&&(console.log("[2048ai] ↩ 切回原集第 "+l+" 集"),S(e))}a.currentCrawlEp=0;const f=g.reduce((e,t)=>e+t.videos.length,0),h=g.filter(e=>0===e.videos.length).map(e=>e.epInfo.start),y=((performance.now()-d)/1e3).toFixed(1),m=(y/t.length).toFixed(2);let v;a.shouldStop?v=`⏹ 已停止 · ${g.length-h.length}/${g.length} 集 · M3U8=${f} · ${y}s (${m}s/集)`:(v=`✅ 完成 · ${g.length-h.length}/${g.length} 集 · M3U8=${f} · 用时 ${y}s (${m}s/集)`,h.length&&(v+=` · 未捕获: ${h.join(",")}`)),ne(v),r=!1,ae(!1),a.shouldStop=!1}function fe(){te();const e=b(location.pathname);if(!e)return void alert("当前页面不是剧集页");v();const t=e.episode,n=e.dramaId,o=_.byEp.get(t),r=o?Array.from(o):[],a={url:location.href,title:`第${t}集`,dateText:"",timestamp:t,epInfo:{start:t,end:t},baseTitle:F()||"短剧"+n,videos:r};ue([a]),J([a],!0),r.length?ne(`✅ 当前页提取完成 · 第${t}集 · ${r.length} 个`):ne(`⚠️ 第${t}集暂无 m3u8，请等待视频加载或手动点一下集数按钮`)}
function he(){if(!document.body)return void e(he,100);try{W=JSON.parse(GM_getValue("2048ai_current","[]"))||[]}catch(e){W=[]}te(),function(){if(O(),D||(D=t(O,o.POPUP_AD_INTERVAL||500)),!U)try{U=new MutationObserver(e=>{for(const t of e)if(t.addedNodes&&t.addedNodes.length>0)return void N()}),U.observe(document.documentElement||document.body,{childList:!0,subtree:!0})}catch(e){}console.log("[2048ai] 🛡️ 弹窗广告监控已启动（CSS 隐藏模式）")}(),ne("就绪，等待页面加载..."),_.onChange=()=>{if(r)return;const e=b(location.pathname);if(!e)return;const t=_.byEp.get(e.episode);if(!t||!t.size)return;const n=Array.from(t);ee([{url:location.href,title:`第${e.episode}集`,dateText:"",timestamp:e.episode,epInfo:{start:e.episode,end:e.episode},baseTitle:F()||"短剧"+e.dramaId,videos:n}]);
const o=Y();if(o.length>1&&o.some(t=>t.epInfo&&t.epInfo.start!==e.episode)){J(o.map(t=>t.epInfo&&t.epInfo.start===e.episode?{...t,url:location.href,videos:n}:t),!0)}};let a=0;const i=t(()=>{if(a++,function(){try{return!(!document.querySelector('[data-testid^="episode-"]')&&!document.querySelector('[data-testid="player-title"]'))}catch(e){return!1}}()){n(i);const e=E(),t=F(),o=Array.from(P()).sort((e,t)=>e-t),r=q();if(console.log("[2048ai] SPA 就绪 | "+(t||"(未知)")+" | ID="+(e||"-")+" | "+o.length+" 集"+(r.length>1?"（共 "+r.length+" 个分段）":"")),e&&o.length){let n=`就绪 · ${t||"短剧"+e} · 共 `;if(r.length>1){let e=0;r.forEach(t=>{const n=G(t.getAttribute("data-testid"));n&&(e=Math.max(e,n.end))}),n+=`${e} 集（${r.length} 个分段）`}else n+=`${o.length} 集`;ne(n);const a=document.getElementById("duanju-start-hint");a&&(a.textContent="点击「开始爬取」自动展开所有分段并逐集抓取")}}else a>120&&(n(i),ne("⚠️ 页面加载超时，仍可手动点击「开始爬取」"))},500)}GM_registerMenuCommand("🎬 抓取当前页视频",()=>{te();try{fe()}catch(e){alert("失败: "+e.message)}}),GM_registerMenuCommand("🚀 打开面板 / 自动切换爬取",()=>{te(),ge()}),"loading"===document.readyState?document.addEventListener("DOMContentLoaded",he):he()}(),
0===t.indexOf("/play/")&&(/(?:^|\.)chengguodj\.com$/.test(e)||/(?:^|\.)vraufytk\.cc$/.test(e))&&function(){const e=(()=>{try{return window.top===window.self}catch(e){return!1}})();
function t(){const e=location.pathname.match(/\/play\/[^\/]+\/(\d+)/);return e?parseInt(e[1],10):1}
if(function(){const n="__chengguo_hook_v21_2__";if(!window[n]){window[n]=!0;try{const e=window.XMLHttpRequest;if(e&&e.prototype){const t=e.prototype.open;e.prototype.open=function(e,n){try{this.__cg_req_url=String(n||"")}catch(e){}return t.apply(this,arguments)};const n=e.prototype.send;e.prototype.send=function(){try{this.addEventListener("loadend",function(){try{const e=(this.getResponseHeader&&this.getResponseHeader("Content-Type")||"").toLowerCase(),t=this.__cg_req_url||"";(o(t)||/mpegurl|m3u8/.test(e))&&r(t,"xhr")}catch(e){}})}catch(e){}return n.apply(this,arguments)}}}catch(e){}try{if("function"==typeof window.fetch){const e=window.fetch;window.fetch=function(t,n){let a="";try{a="string"==typeof t?t:t&&t.url||""}catch(e){}const i=e.apply(this,arguments);try{i.then(function(e){try{const t=(e.headers&&e.headers.get("Content-Type")||"").toLowerCase();(o(a)||/mpegurl|m3u8/.test(t))&&r(a,"fetch")}catch(e){}return e}).catch(function(){})}catch(e){}return i}}}catch(e){}try{const e=Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype,"src");e&&e.set&&e.configurable&&Object.defineProperty(HTMLMediaElement.prototype,"src",{configurable:!0,get:e.get,set:function(t){try{o(t)&&r(t,"video-src")}catch(e){}return e.set.call(this,t)}})}catch(e){}}function o(e){if(!e)return!1;const t=String(e);return/\.m3u8(?:[?#]|$)/i.test(t)||/[?&](?:type|format)=m3u8/i.test(t)||/\/m3u8(?:\/|\?|$)/i.test(t)}function r(n,r){try{if(!o(n))return;const a=String(n);if(window.__chengguo_captured=window.__chengguo_captured||[],window.__chengguo_captured.some(e=>e.url===a))return;const i={url:a,ts:Date.now(),ep:t(),source:r||"unknown",_sent:!1};if(window.__chengguo_captured.push(i),!e){try{window.top.postMessage({__chengguo_m3u8_capture__:i},"*"),i._sent=!0}catch(e){}return}try{window.dispatchEvent(new CustomEvent("chengguo:hook",{detail:i}))}catch(e){}}catch(e){}}}(),!e)return void setInterval(function(){const e=window.__chengguo_captured;if(e)for(let t=0;t<e.length;t++){const n=e[t];if(!n._sent)try{window.top.postMessage({__chengguo_m3u8_capture__:n},"*"),n._sent=!0}catch(e){}}},1e3);
const n={IFRAME_CONCURRENCY:3,IFRAME_TIMEOUT_MS:8e3,IFRAME_GRACE_MS:500,SAVE_DIR:"E:/Downloads",OUTPUT_EXT:".txt",M3U8_OUTPUT_SUFFIX:"_m3u8",PAD_WIDTH:2,M3U8_FIELDS:["name","url","full-request"],M3U8_FIELD_SEP:"#",EMBED_REFERER:!0,EMBED_USER_AGENT:!0,EMBED_COOKIE:!0,EMBED_ORIGIN:!0,EMBED_CDN_AUTH:!0,USER_AGENT:navigator.userAgent||"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/154.0.0.0 Safari/537.36",LOG_MAX_MEM:2e3,LOG_MAX_PERSIST:500};let o=!1,r=!1;const a={shouldStop:!1};
function i(e){return String(null==e?"":e).replace(/[&<>"']/g,e=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[e]))}function l(e){return String(null==e?"":e).replace(/"/g,'\\"')}function s(e){return String(e).padStart(n.PAD_WIDTH,"0")}function c(e){if(!e)return!1;const t=String(e);return/\.m3u8(?:[?#]|$)/i.test(t)||/[?&](?:type|format)=m3u8/i.test(t)||/\/m3u8(?:\/|\?|$)/i.test(t)}function u(e){return navigator.clipboard&&navigator.clipboard.writeText?navigator.clipboard.writeText(e):new Promise((t,n)=>{const o=document.createElement("textarea");o.value=e,o.style.cssText="position:fixed;top:-1000px;left:-1000px;opacity:0;",document.body.appendChild(o),o.select();try{document.execCommand("copy"),t()}catch(e){n(e)}document.body.removeChild(o)})}function d(e){return null==e?"":String(e).replace(/\|/g,"%7C").replace(/\r?\n/g," ")}function p(){try{return d(document.cookie||"")}catch(e){return""}}
const g={INFO:"#93c5fd",OK:"#4ade80",WARN:"#fbbf24",ERROR:"#f87171",DEBUG:"#a1a1aa"},f={entries:[],debugEnabled:!1,autoScroll:!0,_saveTimer:null,_fmt(e){const t=new Date(e),n=e=>String(e).padStart(2,"0");return`${t.getFullYear()}-${n(t.getMonth()+1)}-${n(t.getDate())} ${n(t.getHours())}:${n(t.getMinutes())}:${n(t.getSeconds())}`},add(e,t){("DEBUG"!==e||this.debugEnabled)&&(this.entries.push({ts:Date.now(),level:e,msg:String(t)}),this.entries.length>n.LOG_MAX_MEM&&this.entries.splice(0,this.entries.length-n.LOG_MAX_MEM),console.log(`[橙果] [${String(e||"INFO").padEnd(5)}] ${t}`),y(),this._scheduleSave())},info(e){this.add("INFO",e)},ok(e){this.add("OK",e)},warn(e){this.add("WARN",e)},error(e){this.add("ERROR",e)},debug(e){this.add("DEBUG",e)},setDebug(e){this.debugEnabled=!!e;try{GM_setValue("chengguo_debug",!!e)}catch(e){}this.add("INFO","Debug 模式已 "+(e?"开启":"关闭")),y()},setAutoScroll(e){this.autoScroll=!!e;try{GM_setValue("chengguo_autoscroll",!!e)}catch(e){}},_scheduleSave(){this._saveTimer||(this._saveTimer=setTimeout(()=>{this._saveTimer=null,this.save()},1500))},save(){try{GM_setValue("chengguo_logs",JSON.stringify(this.entries.slice(-n.LOG_MAX_PERSIST)))}catch(e){}},load(){try{const e=JSON.parse(GM_getValue("chengguo_logs","[]"));Array.isArray(e)&&(this.entries=e.filter(e=>e&&e.ts&&"string"==typeof e.msg))}catch(e){this.entries=[]}try{this.debugEnabled=!!GM_getValue("chengguo_debug",!1)}catch(e){}try{this.autoScroll=!1!==GM_getValue("chengguo_autoscroll",!0)}catch(e){}},clear(){this.entries=[];try{GM_setValue("chengguo_logs","[]")}catch(e){}y()},toText(){return this.entries.map(e=>`[${this._fmt(e.ts)}] [${String(e.level||"INFO").padEnd(5)}] ${e.msg}`).join("\n")},count(){return this.entries.length},stats(){const e={INFO:0,OK:0,WARN:0,ERROR:0,DEBUG:0};for(const t of this.entries)null!=e[t.level]&&e[t.level]++;return e}};let h=!1;function y(){h||(h=!0,requestAnimationFrame(()=>{h=!1,m(),b()}))}function m(){const e=document.getElementById("duanju-log-box");e&&"none"!==e.style.display&&(f.entries.length?(e.innerHTML=f.entries.map(e=>{const t=g[e.level]||"#e4e4e7";return`<span style="color:#525252;">[${f._fmt(e.ts)}]</span> <span style="color:${t};">[${String(e.level||"INFO").padEnd(5)}]</span> <span style="color:#e4e4e7;">${i(e.msg)}</span>`}).join("\n"),f.autoScroll&&(e.scrollTop=e.scrollHeight)):e.innerHTML='<span style="color:#71717a;">(暂无日志)</span>')}function b(){const e=document.getElementById("duanju-log-count");if(!e)return;const t=f.stats();e.innerHTML=`共 ${f.count()} 条 · <span style="color:${g.INFO};">I:${t.INFO}</span> <span style="color:${g.OK};">O:${t.OK}</span> <span style="color:${g.WARN};">W:${t.WARN}</span> <span style="color:${g.ERROR};">E:${t.ERROR}</span> <span style="color:${g.DEBUG};">D:${t.DEBUG}</span>`}
const E=new Map,x=new Set,_=new Set;// 已通过 payload 精确捕获的 ep，Hook 不再写入
function v(e){if(!e||!e.url)return;const t=e.ep||1;
if(_.has(t))return void f.debug(`第${s(t)}集 已有精确 URL，忽略 Hook: ${String(e.url).slice(0,60)}…`);E.has(t)||E.set(t,[]);const n=E.get(t);if(!(n.indexOf(e.url)>=0)){n.push(e.url),x.has(t)?f.debug(`第${s(t)}集 追加 m3u8 (${e.source||"?"})`):(x.add(t),f.ok(`🎯 第${s(t)}集 捕获 m3u8 (${e.source||"?"})`));try{window.dispatchEvent(new CustomEvent("chengguo:m3u8",{detail:{ep:t,url:e.url}}))}catch(e){}}}
function w(e,t,n){if(!e||!t)return!1;try{const o=e.getElementById("__NUXT_DATA__");if(!o)return!1;const r=
function(e){if(!e)return null;const t=String(e).replace(/\\u002F/g,"/").replace(/\\u002f/g,"/").replace(/\\\//g,"/").match(/https?:\/\/[^"\\\s]*?\.m3u8(?:\?[^"\\\s]*)?/i);return t?t[0].replace(/[,}\]]+$/,""):null}(o.textContent);if(!r)return!1;const a=E.has(t)&&E.get(t).length>0;_.add(t),E.set(t,[r]),x.add(t);const i=n||"__NUXT_DATA__";a?f.ok(`第${s(t)}集 ★ 精确捕获覆盖 Hook 结果（${i}）`):f.ok(`🎯 第${s(t)}集 精确捕获（${i}）`);try{window.dispatchEvent(new CustomEvent("chengguo:m3u8",{detail:{ep:t,url:r}}))}catch(e){}return!0}catch(e){return!1}}window.addEventListener("chengguo:hook",e=>v(e.detail)),window.addEventListener("message",e=>{const t=e.data;t&&t.__chengguo_m3u8_capture__&&v(t.__chengguo_m3u8_capture__)}),setTimeout(()=>{window.__chengguo_captured&&window.__chengguo_captured.forEach(v)},100);
let $=null;function S(){const e=document.getElementById("duanju-status-box");if(!e||"none"===e.style.display)return;const t=M(),n=[`URL          : ${location.href}`,`isRunning    : ${o}`,`shouldStop   : ${a.shouldStop}`,"meta         : "+(t?"✅ 已解析":"❌ 未找到")];t&&n.push(`  slug=${t.id} | total=${t.total} | ep=${t.currentEp}`),n.push(`捕获集数     : ${E.size}`),n.push(`精确捕获集数 : ${_.size}`),n.push("--- Hook 状态 ---"),n.push("XHR  : ✅   fetch : ✅   video.src : ✅"),E.size&&(n.push("--- 已捕获 ---"),Array.from(E.keys()).sort((e,t)=>e-t).forEach(e=>{const t=_.has(e)?"★":" ";n.push(` ${t}第${s(e)}集: ${E.get(e).length} 个`)})),e.textContent=n.join("\n")}
function M(){const e=function(){const e=location.pathname.match(/\/play\/([^\/]+)/);return e?e[1]:""}();if(!e)return null;const n=t();let o=0,r="";try{const e=(document.body?document.body.innerText:"").match(/选集\s*第\d+\/共(\d+)集/);e&&(o=parseInt(e[1],10))}catch(e){}try{const e=document.title.match(/^(.+?)\s*第\d+集/);e&&(r=e[1].trim())}catch(e){}if(!r)try{const e=document.querySelector('meta[property="og:title"]');if(e){const t=(e.getAttribute("content")||"").match(/^(.+?)\s*第\d+集/);t&&(r=t[1].trim())}}catch(e){}if(!r)try{const e=document.querySelector("h1");e&&(r=e.textContent.trim())}catch(e){}return o||(o=n),{id:e,total:o,currentEp:n,name:r}}
let T=[],k=null;function R(){return T}function j(e,t){if(T=e||[],t){k&&(clearTimeout(k),k=null);try{GM_setValue("chengguo_current",JSON.stringify(T))}catch(e){}}else k||(k=setTimeout(()=>{k=null;try{GM_setValue("chengguo_current",JSON.stringify(T))}catch(e){}},800))}
function I(e,t){return e.map(e=>{const n=location.origin+"/play/"+t.id+"/"+e.ep,o=e.urls&&e.urls.length?e.urls.slice():e.url?[e.url]:[];return{url:n,title:`第${s(e.ep)}集`,timestamp:e.ep,epInfo:{start:e.ep,end:e.ep},baseTitle:t.name,videos:o,_error:e.error||(o.length?null:"未捕获")}})}
function A(e,t,n){const o=function(){let e=document.getElementById("duanju-ctxmenu");return e||(e=document.createElement("div"),e.id="duanju-ctxmenu",e.style.cssText="position:fixed;z-index:2147483647;background:#27272a;color:#e4e4e7;border:1px solid #3f3f46;border-radius:6px;padding:4px 0;min-width:240px;box-shadow:0 10px 30px rgba(0,0,0,0.65);font:12px/1.5 ui-monospace,Menlo,monospace;display:none;user-select:none;",document.body.appendChild(e),document.addEventListener("click",()=>{e.style.display="none"},!0),document.addEventListener("contextmenu",t=>{t.target.closest("#duanju-ctxmenu")||(e.style.display="none")},!0),document.addEventListener("scroll",()=>{e.style.display="none"},!0),window.addEventListener("blur",()=>{e.style.display="none"}),document.addEventListener("keydown",t=>{"Escape"===t.key&&(e.style.display="none")}),e)}();o.innerHTML=n.map((e,t)=>`<div class="duanju-ctx-item" data-idx="${t}" style="padding:6px 14px;cursor:pointer;white-space:nowrap;">${i(e.label)}</div>`).join(""),o.style.display="block",o.style.left="0px",o.style.top="0px";const r=o.getBoundingClientRect();let a=e,l=t;a+r.width>window.innerWidth-4&&(a=window.innerWidth-r.width-8),l+r.height>window.innerHeight-4&&(l=window.innerHeight-r.height-8),a<4&&(a=4),l<4&&(l=4),o.style.left=a+"px",o.style.top=l+"px",o.querySelectorAll(".duanju-ctx-item").forEach(e=>{e.onmouseenter=()=>e.style.background="#3f3f46",e.onmouseleave=()=>e.style.background="transparent",e.onclick=t=>{t.stopPropagation();const r=+e.dataset.idx;try{n[r].onClick()}catch(e){console.error(e)}o.style.display="none"}})}function O(e,t,o){return[{label:"📋 复制 m3u8 地址",onClick:()=>u(e).then(()=>C("✅ 已复制 m3u8 地址"))},{label:"📋 复制文件名",onClick:()=>u(t+".ts").then(()=>C("✅ 已复制文件名"))},{label:"📋 复制 Fluent-M3U8 条目（3 字段）",onClick:()=>u(H(t,e,o)).then(()=>C("✅ 已复制 Fluent-M3U8"))},{label:"📋 复制 yt-dlp 命令（备用）",onClick:()=>u(function(e,t,o){const r=n.SAVE_DIR?n.SAVE_DIR.replace(/\\/g,"/"):"",a=[`yt-dlp "${l(e)}"`];a.push(`-o "${l((t||"video")+".%(ext)s")}"`),r&&a.push(`-P "${l(r)}"`);n.EMBED_REFERER&&a.push(`--referer "${l(o||location.href)}"`);n.EMBED_USER_AGENT&&a.push(`--user-agent "${l(n.USER_AGENT)}"`);if(n.EMBED_COOKIE){const e=document.cookie||"";e&&a.push(`--add-header "Cookie: ${l(e)}"`)}n.EMBED_ORIGIN&&a.push(`--add-header "Origin: ${l(location.origin)}"`);return a.join(" ")}
(e,t,o)).then(()=>C("✅ 已复制 yt-dlp 命令"))},{label:"🌐 在新标签页打开",onClick:()=>{window.open(e,"_blank")}}]}
function D(){let e=document.getElementById("duanju-panel");if(e)return e;var t;e=document.createElement("div"),e.id="duanju-panel",e.style.cssText="position:fixed;top:12px;right:12px;z-index:2147483646;width:780px;max-width:94vw;max-height:90vh;overflow:auto;background:#18181b;color:#e4e4e7;font:12px/1.55 ui-monospace,Menlo,monospace;padding:14px;border-radius:10px;box-shadow:0 12px 48px rgba(0,0,0,0.75);border:1px solid #3f3f46;",e.innerHTML=`\n                <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">\n                    <b style="color:#fff;font-size:13px;">⚡ 橙果短剧 · Fluent-M3U8 三字段</b>\n                    <button id="duanju-close" style="padding:3px 10px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:4px;">✕</button>\n                </div>\n                <div style="margin-bottom:10px;display:flex;align-items:center;flex-wrap:wrap;gap:8px;">\n                    <button id="duanju-start" style="padding:8px 18px;cursor:pointer;background:#2563eb;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🚀 并发深度爬取</button>\n                    <button id="duanju-current" style="padding:8px 18px;cursor:pointer;background:#7c3aed;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🎬 抓取当前页</button>\n                    <button id="duanju-stop" style="padding:8px 12px;cursor:pointer;background:#dc2626;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;display:none;">⏹ 停止</button>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-referer" type="checkbox" ${n.EMBED_REFERER?"checked":""}> Referer</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-ua" type="checkbox" ${n.EMBED_USER_AGENT?"checked":""}> UA</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cookie" type="checkbox" ${n.EMBED_COOKIE?"checked":""}> Cookie</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-origin" type="checkbox" ${n.EMBED_ORIGIN?"checked":""}> Origin</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cdnauth" type="checkbox" ${n.EMBED_CDN_AUTH?"checked":""}> x-cdn-auth</label>\n                    <span id="duanju-start-hint" style="color:#71717a;font-size:11px;flex-basis:100%;">就绪 · 并发=${n.IFRAME_CONCURRENCY} · 单集超时=${n.IFRAME_TIMEOUT_MS/1e3}s · payload 精确 + 每集单条</span>\n                </div>\n                <div style="margin-bottom:10px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;flex:1;min-width:280px;">保存目录:\n                        <input id="duanju-savedir" type="text" value="${n.SAVE_DIR}" style="flex:1;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:4px 8px;font:inherit;">\n                    </label>\n                    <span style="color:#71717a;font-size:11px;">字段: <b style="color:#22d3ee;">name|url|完整请求</b></span>\n                </div>\n                <div id="duanju-auth-info" style="margin-bottom:10px;padding:6px 10px;background:#422006;border:1px solid #854d0e;border-radius:5px;color:#fbbf24;font-size:11px;line-height:1.5;"></div>\n                <div style="display:flex;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">\n                    <button id="duanju-copy-m3u8" style="padding:6px 16px;cursor:pointer;background:#0891b2;color:#fff;border:none;border-radius:5px;font-weight:bold;font-size:12px;">📋 复制 Fluent-M3U8</button>\n                    <button id="duanju-preview" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">预览</button>\n                    <button id="duanju-log-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📜 日志</button>\n                    <button id="duanju-debug-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#a1a1aa;border:none;border-radius:5px;">🐛 Debug: OFF</button>\n                    <button id="duanju-status-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📊 状态</button>\n                </div>\n                <div id="duanju-aux-bar" style="display:none;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">\n                    <button id="duanju-log-copy" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📋 复制日志</button>\n                    <button id="duanju-log-download" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">💾 下载</button>\n                    <button id="duanju-log-clear" style="padding:5px 12px;cursor:pointer;background:#7f1d1d;color:#e4e4e7;border:none;border-radius:5px;">🗑 清空日志</button>\n                    <label style="color:#a1a1aa;font-size:11px;cursor:pointer;"><input id="duanju-autoscroll" type="checkbox" checked> 自动滚动</label>\n                    <span id="duanju-log-count" style="color:#71717a;font-size:11px;align-self:center;"></span>\n                </div>\n                <div id="duanju-status" style="color:#a1a1aa;margin-bottom:6px;">就绪</div>\n                <div id="duanju-progress" style="display:none;margin-bottom:10px;">\n                    <div style="height:6px;background:#27272a;border-radius:3px;overflow:hidden;">\n                        <div id="duanju-progress-bar" style="height:100%;width:0%;background:linear-gradient(90deg,#2563eb,#16a34a);transition:width 0.15s;"></div>\n                    </div>\n                </div>\n                <div id="duanju-summary" style="margin-bottom:10px;color:#a1a1aa;"></div>\n                <div id="duanju-list"></div>\n                <pre id="duanju-preview-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:300px;overflow:auto;color:#4ade80;font-size:11px;white-space:pre-wrap;word-break:break-all;"></pre>\n                <pre id="duanju-log-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:360px;overflow:auto;font-size:11px;white-space:pre-wrap;word-break:break-all;line-height:1.5;"></pre>\n                <pre id="duanju-status-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:280px;overflow:auto;color:#67e8f9;font-size:11px;white-space:pre-wrap;word-break:break-all;line-height:1.5;"></pre>\n            `,document.body.appendChild(e),(t=e.querySelector("#duanju-list"))&&!t.__duanjuCtxBound&&(t.__duanjuCtxBound=!0,t.addEventListener("contextmenu",e=>{const t=e.target.closest(".duanju-video-row");if(!t)return;e.preventDefault(),e.stopPropagation();const n=t.dataset.videoUrl||"",o=t.dataset.videoName||"video",r=t.dataset.videoReferer||location.href;n&&A(e.clientX,e.clientY,O(n,o,r))})),L(),U(),e.querySelector("#duanju-close").onclick=()=>e.remove(),e.querySelector("#duanju-start").onclick=()=>W(),e.querySelector("#duanju-stop").onclick=()=>{a.shouldStop=!0,f.warn("用户请求停止"),C("⏹ 已请求停止")},e.querySelector("#duanju-current").onclick=()=>{setTimeout(()=>{try{K()}catch(e){C("❌ "+e.message)}},0)},e.querySelector("#duanju-referer").onchange=e=>{n.EMBED_REFERER=e.target.checked},e.querySelector("#duanju-ua").onchange=e=>{n.EMBED_USER_AGENT=e.target.checked},e.querySelector("#duanju-cookie").onchange=e=>{n.EMBED_COOKIE=e.target.checked},e.querySelector("#duanju-origin").onchange=e=>{n.EMBED_ORIGIN=e.target.checked},e.querySelector("#duanju-cdnauth").onchange=e=>{n.EMBED_CDN_AUTH=e.target.checked,U()},e.querySelector("#duanju-savedir").oninput=e=>{n.SAVE_DIR=e.target.value.trim()},e.querySelector("#duanju-copy-m3u8").onclick=()=>{const e=R();if(!e.length)return void alert("还没有爬取结果");const t=q(e);t.length?u(z(t)).then(()=>C("✅ 已复制 Fluent-M3U8（3 字段）")):alert("没有可导出的 m3u8 地址")},e.querySelector("#duanju-preview").onclick=()=>{const t=e.querySelector("#duanju-preview-box");if("block"===t.style.display)return void(t.style.display="none");const o=R(),r=F(o,n.M3U8_OUTPUT_SUFFIX),a=z(q(o));t.textContent=`[保存目录] ${n.SAVE_DIR}\n[格式] Fluent-M3U8 3 字段：name|url|完整请求\n[第6字段] 本网站无 x-cdn-auth，留空\n[去重规则] 每集仅 1 条；跨集重复以第一条为准\n━━━ ${r} ━━━\n\n`+(a||"(空)"),t.style.display="block"};const o=e.querySelector("#duanju-aux-bar"),r=e.querySelector("#duanju-log-box"),i=e.querySelector("#duanju-status-box"),l=e.querySelector("#duanju-log-toggle"),s=e.querySelector("#duanju-debug-toggle"),c=e.querySelector("#duanju-status-toggle");function d(){o.style.display="block"===r.style.display||"block"===i.style.display?"flex":"none"}l.onclick=()=>{const e="block"!==r.style.display;r.style.display=e?"block":"none",l.style.background=e?"#1e3a8a":"#3f3f46",d(),e&&(m(),b())},s.onclick=()=>{const e=!f.debugEnabled;f.setDebug(e),s.textContent="🐛 Debug: "+(e?"ON":"OFF"),s.style.color=e?"#4ade80":"#a1a1aa",s.style.background=e?"#14532d":"#3f3f46"},c.onclick=()=>{const e="block"!==i.style.display;i.style.display=e?"block":"none",c.style.background=e?"#1e3a8a":"#3f3f46",d(),e&&(S(),$||($=setInterval(S,500)))},e.querySelector("#duanju-log-copy").onclick=()=>{const e=f.toText();e?u(e).then(()=>C("✅ 日志已复制")):alert("暂无日志")},e.querySelector("#duanju-log-download").onclick=()=>{const e=f.toText();if(!e)return void alert("暂无日志");const t=new Blob([e],{type:"text/plain;charset=utf-8"}),n=URL.createObjectURL(t),o=new Date,r=e=>String(e).padStart(2,"0"),a=`chengguo_log_${o.getFullYear()}${r(o.getMonth()+1)}${r(o.getDate())}_${r(o.getHours())}${r(o.getMinutes())}${r(o.getSeconds())}.txt`,i=document.createElement("a");i.href=n,i.download=a,document.body.appendChild(i),i.click(),setTimeout(()=>{URL.revokeObjectURL(n),i.remove()},1e3)},e.querySelector("#duanju-log-clear").onclick=()=>{confirm("确定清空所有日志？")&&(f.clear(),f.info("日志已清空"))};const p=e.querySelector("#duanju-autoscroll");return p.checked=f.autoScroll,p.onchange=e=>f.setAutoScroll(e.target.checked),e}function U(){const e=document.getElementById("duanju-auth-info");e&&(e.style.background="#422006",e.style.borderColor="#854d0e",e.style.color="#fbbf24",e.innerHTML="ℹ️ 橙果短剧无 x-cdn-auth 头，第 3 字段留空（保持 3 字段结构）· payload 精确捕获 + 每集仅 1 条")}function C(e){const t=document.getElementById("duanju-status");t&&(t.textContent=e)}function N(e,t){const n=document.getElementById("duanju-progress"),o=document.getElementById("duanju-progress-bar");n&&o&&(n.style.display="block",o.style.width=(t>0?Math.round(100*e/t):0)+"%")}function L(){const e=document.getElementById("duanju-progress");e&&(e.style.display="none")}function B(e){const t=document.getElementById("duanju-start"),o=document.getElementById("duanju-current"),r=document.getElementById("duanju-stop"),a=document.getElementById("duanju-start-hint");t&&(e?(t.disabled=!0,t.textContent="⏳ 爬取中...",t.style.background="#525252",o&&(o.disabled=!0,o.style.opacity="0.5"),r&&(r.style.display="inline-block"),a&&(a.textContent="正在并发加载 iframe 并提取 payload m3u8…")):(t.disabled=!1,t.textContent="🚀 并发深度爬取",t.style.background="#2563eb",o&&(o.disabled=!1,o.style.opacity="1"),r&&(r.style.display="none"),a&&(a.textContent=`就绪 · 并发=${n.IFRAME_CONCURRENCY} · 单集超时=${n.IFRAME_TIMEOUT_MS/1e3}s · payload 精确 + 每集单条`),L()))}
function F(e,t=""){const o=function(e){if(!e)return"untitled";let t=String(e).replace(/[<>:"/\\|?*\x00-\x1F]/g,"_").replace(/\s+/g," ").replace(/^[\s.]+|[\s.]+$/g,"").trim();return/^(CON|PRN|AUX|NUL|COM\d|LPT\d)$/i.test(t)&&(t="_"+t),t.length>80&&(t=t.slice(0,80).trim()),t||"untitled"}(function(e){const t=e.map(e=>(e.baseTitle||"").trim()).filter(Boolean);if(!t.length)return"橙果短剧";let n=t[0];for(let e=1;e<t.length;e++){let o=0;for(;o<n.length&&o<t[e].length&&n[o]===t[e][o];)o++;if(n=n.slice(0,o).trim(),!n)break}return n=n.replace(/[\s\-_·,，。.、:：]+$/,""),n&&n.length>=2?n:t[0]}(e));return o+(t||"")+n.OUTPUT_EXT}function P(e){const t=e.baseTitle||"",n=`第${s(e.seq)}集`,o=e.original||n;return t?`${t} ${o}`:o}
function q(e){const t=[],n=new Set;for(const o of e){const e=(o.videos||[]).filter(c);if(!e.length)continue;const r=o.epInfo&&o.epInfo.start||o.timestamp||0,a=e[0];if(n.has(a)){f.debug(`第${s(r)}集 URL 已被前面集使用，跳过: ${a.slice(0,60)}…`);continue}e.length>1&&f.debug(`第${s(r)}集 有 ${e.length} 条 URL，只取第一条`),n.add(a);const i=o.url||location.href,l=o.baseTitle||"",u={url:a,seq:r>0?r:1,original:r>0?`第${s(r)}集`:"",baseTitle:l,referer:i,name:""};u.name=P(u),t.push(u)}return t}
function G(e,t){const o=[];let r=null;try{r=new URL(e||location.href,location.href)}catch(e){}o.push("GET "+(r?r.href:e||"")+" HTTP/1.1"),r&&o.push("Host: "+r.host),o.push("Referer: "+(t||location.href));try{o.push("User-Agent: "+(n.USER_AGENT||navigator.userAgent||""))}catch(e){}try{const e=document.cookie||"";e&&o.push("Cookie: "+e)}catch(e){}try{o.push("Origin: "+location.origin)}catch(e){}
try{if("function"==typeof getFingerprintHeaders){const t=getFingerprintHeaders(e);for(const e in t)null!=t[e]&&""!==t[e]&&o.push(e+": "+t[e])}}catch(e){}
try{{const e=null;e&&e.key&&e.value&&o.push(e.key+": "+e.value)}}catch(e){}return o.join("; ")}function H(e,t,o){const r={name:d(e||"video"),url:d(t),referer:n.EMBED_REFERER?d(o||location.href):"",ua:n.EMBED_USER_AGENT?d(n.USER_AGENT):"",cookie:n.EMBED_COOKIE?p():"","full-request":G(t,o)};return n.M3U8_FIELDS.map(e=>null!=r[e]?String(r[e]):"").join(n.M3U8_FIELD_SEP)}function z(e){return e.map(e=>H(e.name,e.url,e.referer)).join("\n")}function X(e){const t=document.getElementById("duanju-list"),o=document.getElementById("duanju-summary");if(!t)return;const r=q(e),a=new Map;r.forEach(e=>a.set(e.url,e));
const l=new Map;r.forEach(e=>{l.has(e.seq)||l.set(e.seq,[]),l.get(e.seq).push(e.url)});const s=e.length?F(e,n.M3U8_OUTPUT_SUFFIX):"—";let u="";e.forEach((e,t)=>{u+='<div style="margin-bottom:12px;padding-bottom:10px;border-bottom:1px solid #27272a;">';const n=e.epInfo&&e.epInfo.start||e.timestamp||t+1,o=l.get(n)||[],r=o[0]&&a.get(o[0])?.name||e.title,s=o.length?"✅":e._error?"❌":"⏳";if(u+=`<div style="color:#fbbf24;font-weight:bold;">${s} [${t+1}] ${i(r)}</div>`,o.length)o.forEach(t=>{const n=a.get(t),o=n?n.name+".ts":"video.ts",r=n&&n.referer||e.url||location.href;u+=`<div class="duanju-video-row" data-video-url="${i(t)}" data-video-name="${i(n?n.name:"video")}" data-video-referer="${i(r)}" style="margin-left:6px;word-break:break-all;cursor:context-menu;padding:2px 4px;">\n                            <span style="color:#22d3ee;font-weight:bold;">${i(o)}</span>\n                            <div style="color:#4ade80;margin-left:6px;">${i(t)}</div>\n                        </div>`});else{const t=(e.videos||[]).filter(c).length>0?"URL 已被前面集使用":e._error||"未捕获 m3u8";u+=`<div style="color:#f87171;margin-left:6px;font-size:11px;">❌ ${i(t)}</div>`}u+="</div>"}),t.innerHTML=u;const d=new Set(r.map(e=>e.url)),p=e.filter(e=>(e.videos||[]).some(e=>d.has(e))).length,g=e.length-p;o.innerHTML=`\n                <span style="color:#4ade80;">✓ ${p}</span> /\n                <span style="color:#f87171;">✗ ${g}</span> · 共 ${e.length} 集 ·\n                <span style="color:#22d3ee;">${r.length}</span> 条<br>\n                <span style="color:#e4e4e7;">📄 文件名: </span><span style="color:#22d3ee;">${i(s)}</span>\n                <span style="color:#71717a;">(${r.length} 行 · 3 字段 · 每集仅 1 条)</span>\n            `,j(e,!1),b()}
async function V(e,t){if(a.shouldStop)return;if(E.has(e)&&E.get(e).length>0)return void f.info(`第${s(e)}集 ✅ 已捕获，跳过`);const o=location.origin+"/play/"+t+"/"+e;f.info(`📺 第${s(e)}集 加载中…`);const r=document.createElement("iframe");r.style.cssText="position:fixed;left:0;top:0;width:2px;height:2px;opacity:0.01;pointer-events:none;border:0;z-index:-1;",r.setAttribute("allow","autoplay"),r.src=o,document.body.appendChild(r);let i=null;try{await new Promise(e=>{let t=!1;const o=()=>{t||(t=!0,e())};r.onload=o,r.onerror=o,setTimeout(o,n.IFRAME_TIMEOUT_MS)});let t=null;try{t=r.contentDocument||r.contentWindow&&r.contentWindow.document}catch(t){f.debug(`第${s(e)}集 读取 iframe document 失败: ${t.message}`)}if(w(t,e,"__NUXT_DATA__@iframe"));else{f.debug(`第${s(e)}集 payload 未命中，回退 Hook`);const t=new Promise(t=>{i=n=>{n.detail&&n.detail.ep===e&&t("captured")},window.addEventListener("chengguo:m3u8",i),E.has(e)&&E.get(e).length>0&&t("captured")});if(await Promise.race([t,(l=2e3,new Promise(e=>setTimeout(e,l))).then(()=>"timeout")]),E.has(e)&&E.get(e).length>1){const t=E.get(e).length;E.set(e,[E.get(e)[0]]),f.warn(`第${s(e)}集 Hook 捕获 ${t} 条，截断为 1 条`)}E.has(e)&&E.get(e).length>0?f.ok(`第${s(e)}集 ✅ 捕获（Hook 兜底）`):f.warn(`第${s(e)}集 ⚠️ 未捕获（手动播放后重试）`)}}finally{i&&window.removeEventListener("chengguo:m3u8",i);try{r.remove()}catch(e){}}var l}
async function W(){if(o)return;D(),U();const e=M();if(!e)return f.error("无法从页面解析剧集信息（/play/{slug}/{ep}）"),void C("❌ 无法获取剧集信息");e.total<=1&&f.warn("总集数解析为 1，可能页面选集未加载完成，请稍后重试"),
w(document,e.currentEp,"__NUXT_DATA__@main");
for(const[e,t]of E)t.length>1&&!_.has(e)&&(f.debug(`第${s(e)}集 清理 ${t.length} 条 → 1 条`),E.set(e,[t[0]]));f.info("══════════════════════════════════════"),f.info(`🚀 并发深度爬取 | ${e.name} | slug=${e.id} | 总集数=${e.total}`),f.info(`并发=${n.IFRAME_CONCURRENCY} · 单集超时=${n.IFRAME_TIMEOUT_MS/1e3}s`),f.info("输出：Fluent-M3U8 3 字段 | 策略：payload 精确 → Hook 兜底 → 每集单条"),o=!0,a.shouldStop=!1,B(!0),N(0,e.total),window.__chengguo_captured&&window.__chengguo_captured.forEach(v);const t=performance.now();let r=0;for(let t=1;t<=e.total;t++)E.has(t)&&E.get(t).length>0&&r++;r>0&&f.info(`已有 ${r} 集已捕获，自动跳过`);let i=r;N(i,e.total);const l=[];for(let t=1;t<=e.total;t++)E.has(t)&&E.get(t).length>0||l.push(async()=>{a.shouldStop||(await V(t,e.id),i++,N(i,e.total),C(`⚡ ${i}/${e.total} · 第${s(t)}集完成`))});await async function(e,t){const n=new Set;for(const o of e){if(a.shouldStop)break;const e=Promise.resolve().then(()=>o());let r;r=e.finally(()=>n.delete(r)),n.add(r),n.size>=t&&await Promise.race(n)}await Promise.allSettled(Array.from(n))}(l,n.IFRAME_CONCURRENCY);const u=[];for(let t=1;t<=e.total;t++){const e=(E.get(t)||[]).filter(c),n=[];e.forEach(e=>{n.indexOf(e)<0&&n.push(e)}),u.push({ep:t,url:n[0]||null,urls:n,error:n.length?null:"未捕获"})}const d=I(u,e);X(d),j(d,!0);const p=u.filter(e=>e.url).length,g=u.length-p,h=((performance.now()-t)/1e3).toFixed(1);f.info("──────────────────────────────────────"),f.info(`📊 汇总: 成功 ${p} / 失败 ${g} / 总计 ${u.length} · 用时 ${h}s`),f.info(`🎯 精确捕获: ${_.size} 集 · Hook 兜底: ${E.size-_.size} 集`),f.info("══════════════════════════════════════"),C(`✅ 完成 · ${p}/${u.length} 集 · 用时 ${h}s`),o=!1,B(!1),a.shouldStop=!1}function K(){if(r)return;r=!0,setTimeout(()=>{r=!1},500),D();const e=M();if(!e)return void alert("无法获取剧集信息");const t=e.currentEp;
w(document,t,"__NUXT_DATA__@main");const n=(E.get(t)||[]).filter(c);if(!n.length)return f.warn(`当前页 第${t}集 尚未捕获 m3u8，请先播放视频`),void C("⚠️ 请先播放视频，Hook 会自动捕获");const o=I([{ep:t,url:n[0],urls:[n[0]],error:null}],e);X(o),j(o,!0),f.ok(`抓取当前页 · 第${t}集 · 1 个 m3u8`),C(`✅ 当前页第${t}集已提取`)}
function Y(){if(!document.body)return void setTimeout(Y,100);f.load(),D();const e=document.getElementById("duanju-debug-toggle");e&&(e.textContent="🐛 Debug: "+(f.debugEnabled?"ON":"OFF"),e.style.color=f.debugEnabled?"#4ade80":"#a1a1aa",e.style.background=f.debugEnabled?"#14532d":"#3f3f46");const n=document.getElementById("duanju-autoscroll");n&&(n.checked=f.autoScroll);
try{const e=t();w(document,e,"__NUXT_DATA__@main")}catch(e){}f.info(`面板已就绪 | ${location.host}${location.pathname}`),C("就绪，等待页面加载...");let o=0;const r=setInterval(()=>{o++;const e=M();e&&e.total>0?(clearInterval(r),U(),f.info(`SPA 就绪 | ${e.name} | slug=${e.id} | 共 ${e.total} 集 | 当前第 ${e.currentEp} 集`),C(`就绪 · ${e.name} · 共 ${e.total} 集`)):o>100&&(clearInterval(r),f.warn("页面 meta 加载超时"),C("⚠️ 页面 meta 加载超时"))},100)}GM_registerMenuCommand("🎬 抓取当前页视频",()=>{D();try{K()}catch(e){alert("失败: "+e.message)}}),GM_registerMenuCommand("🚀 并发深度爬取",()=>{D(),W()}),GM_registerMenuCommand("🐛 切换 Debug 模式",()=>{D(),f.setDebug(!f.debugEnabled);const e=document.getElementById("duanju-debug-toggle");e&&(e.textContent="🐛 Debug: "+(f.debugEnabled?"ON":"OFF"),e.style.color=f.debugEnabled?"#4ade80":"#a1a1aa",e.style.background=f.debugEnabled?"#14532d":"#3f3f46")}),GM_registerMenuCommand("📜 导出日志到剪贴板",()=>{D();const e=f.toText();e?u(e).then(()=>alert("日志已复制（"+f.count()+" 条）")):alert("暂无日志")}),"loading"===document.readyState?document.addEventListener("DOMContentLoaded",Y):Y()}(),
0===t.indexOf("/video/")&&/(?:^|\.)hgaihub\.com$/.test(e)&&function(){const e=(()=>{try{return window.top===window.self}catch(e){return!1}})();
function t(e){const t=(e||location.pathname).match(/^\/video\/(\d+)(?:\/ep-(\d+))?\/?$/);return t?{id:t[1],ep:t[2]?parseInt(t[2],10):1}:null}function n(e,t){return 1===t?location.origin+"/video/"+e+"/":location.origin+"/video/"+e+"/ep-"+t+"/"}
if(
function(){const n="__huanggua_hook_v1__";if(!window[n]){window[n]=!0;try{const e=window.XMLHttpRequest;if(e&&e.prototype){const t=e.prototype.open;e.prototype.open=function(e,n){try{this.__hg_req_url=String(n||"")}catch(e){}return t.apply(this,arguments)};const n=e.prototype.send;e.prototype.send=function(){try{this.addEventListener("loadend",function(){try{const e=(this.getResponseHeader&&this.getResponseHeader("Content-Type")||"").toLowerCase(),t=this.__hg_req_url||"";(o(t)||/mpegurl|m3u8/.test(e))&&a(t,"xhr")}catch(e){}})}catch(e){}return n.apply(this,arguments)}}}catch(e){}try{if("function"==typeof window.fetch){const e=window.fetch;window.fetch=function(t,n){let r="";try{r="string"==typeof t?t:t&&t.url||""}catch(e){}const i=e.apply(this,arguments);try{i.then(function(e){try{const t=(e.headers&&e.headers.get("Content-Type")||"").toLowerCase();(o(r)||/mpegurl|m3u8/.test(t))&&a(r,"fetch")}catch(e){}return e}).catch(function(){})}catch(e){}return i}}}catch(e){}}function o(e){if(!e)return!1;const t=String(e);return/^https?:\/\//i.test(t)&&/\.m3u8(?:[?#]|$)/i.test(t)}function r(){const e=t(location.pathname);return e?e.ep:1}function a(t,n){try{if(!o(t))return;const a=String(t);if(window.__huanggua_captured=window.__huanggua_captured||[],window.__huanggua_captured.some(e=>e.url===a))return;const i={url:a,ts:Date.now(),ep:r(),source:n||"unknown",_sent:!1};if(window.__huanggua_captured.push(i),!e){try{window.top.postMessage({__huanggua_m3u8_capture__:i},"*"),i._sent=!0}catch(e){}return}try{window.dispatchEvent(new CustomEvent("huanggua:hook",{detail:i}))}catch(e){}}catch(e){}}}(),!e)
return void setInterval(function(){const e=window.__huanggua_captured;if(e)for(let t=0;t<e.length;t++){const n=e[t];if(!n._sent)try{window.top.postMessage({__huanggua_m3u8_capture__:n},"*"),n._sent=!0}catch(e){}}},1e3);
const o={IFRAME_CONCURRENCY:3,IFRAME_TIMEOUT_MS:1e4,IFRAME_SETTLE_MS:200,SAVE_DIR:"E:/Downloads",OUTPUT_EXT:".txt",M3U8_OUTPUT_SUFFIX:"_m3u8",PAD_WIDTH:2,M3U8_FIELDS:["name","url","full-request"],M3U8_FIELD_SEP:"#",EMBED_REFERER:!0,EMBED_USER_AGENT:!0,EMBED_COOKIE:!0,EMBED_ORIGIN:!0,EMBED_CDN_AUTH:!0,USER_AGENT:navigator.userAgent||"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/154.0.0.0 Safari/537.36",LOG_MAX_MEM:2e3,LOG_MAX_PERSIST:500};let r=!1,a=!1;const i={shouldStop:!1},l=e=>new Promise(t=>setTimeout(t,e));
function s(e){return String(null==e?"":e).replace(/[&<>"']/g,e=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[e]))}function c(e){return String(null==e?"":e).replace(/"/g,'\\"')}function u(e){return String(e).padStart(o.PAD_WIDTH,"0")}function d(e){if(!e)return!1;const t=String(e);return/^https?:\/\//i.test(t)&&/\.m3u8(?:[?#]|$)/i.test(t)}function p(e){return navigator.clipboard&&navigator.clipboard.writeText?navigator.clipboard.writeText(e):new Promise((t,n)=>{const o=document.createElement("textarea");o.value=e,o.style.cssText="position:fixed;top:-1000px;left:-1000px;opacity:0;",document.body.appendChild(o),o.select();try{document.execCommand("copy"),t()}catch(e){n(e)}document.body.removeChild(o)})}function g(e){return null==e?"":String(e).replace(/\|/g,"%7C").replace(/\r?\n/g," ")}function f(){try{return g(document.cookie||"")}catch(e){return""}}
const h={INFO:"#93c5fd",OK:"#4ade80",WARN:"#fbbf24",ERROR:"#f87171",DEBUG:"#a1a1aa"},y={entries:[],debugEnabled:!1,autoScroll:!0,_saveTimer:null,_fmt(e){const t=new Date(e),n=e=>String(e).padStart(2,"0");return`${t.getFullYear()}-${n(t.getMonth()+1)}-${n(t.getDate())} ${n(t.getHours())}:${n(t.getMinutes())}:${n(t.getSeconds())}`},add(e,t){("DEBUG"!==e||this.debugEnabled)&&(this.entries.push({ts:Date.now(),level:e,msg:String(t)}),this.entries.length>o.LOG_MAX_MEM&&this.entries.splice(0,this.entries.length-o.LOG_MAX_MEM),console.log(`[黄瓜] [${String(e||"INFO").padEnd(5)}] ${t}`),b(),this._scheduleSave())},info(e){this.add("INFO",e)},ok(e){this.add("OK",e)},warn(e){this.add("WARN",e)},error(e){this.add("ERROR",e)},debug(e){this.add("DEBUG",e)},setDebug(e){this.debugEnabled=!!e;try{GM_setValue("huanggua_debug",!!e)}catch(e){}this.add("INFO","Debug 模式已 "+(e?"开启":"关闭")),b()},setAutoScroll(e){this.autoScroll=!!e;try{GM_setValue("huanggua_autoscroll",!!e)}catch(e){}},_scheduleSave(){this._saveTimer||(this._saveTimer=setTimeout(()=>{this._saveTimer=null,this.save()},1500))},save(){try{GM_setValue("huanggua_logs",JSON.stringify(this.entries.slice(-o.LOG_MAX_PERSIST)))}catch(e){}},load(){try{const e=JSON.parse(GM_getValue("huanggua_logs","[]"));Array.isArray(e)&&(this.entries=e.filter(e=>e&&e.ts&&"string"==typeof e.msg))}catch(e){this.entries=[]}try{this.debugEnabled=!!GM_getValue("huanggua_debug",!1)}catch(e){}try{this.autoScroll=!1!==GM_getValue("huanggua_autoscroll",!0)}catch(e){}},clear(){this.entries=[];try{GM_setValue("huanggua_logs","[]")}catch(e){}b()},toText(){return this.entries.map(e=>`[${this._fmt(e.ts)}] [${String(e.level||"INFO").padEnd(5)}] ${e.msg}`).join("\n")},count(){return this.entries.length},stats(){const e={INFO:0,OK:0,WARN:0,ERROR:0,DEBUG:0};for(const t of this.entries)null!=e[t.level]&&e[t.level]++;return e}};let m=!1;function b(){m||(m=!0,requestAnimationFrame(()=>{m=!1,E(),x()}))}function E(){const e=document.getElementById("duanju-log-box");e&&"none"!==e.style.display&&(y.entries.length?(e.innerHTML=y.entries.map(e=>{const t=h[e.level]||"#e4e4e7";return`<span style="color:#525252;">[${y._fmt(e.ts)}]</span> <span style="color:${t};">[${String(e.level||"INFO").padEnd(5)}]</span> <span style="color:#e4e4e7;">${s(e.msg)}</span>`}).join("\n"),y.autoScroll&&(e.scrollTop=e.scrollHeight)):e.innerHTML='<span style="color:#71717a;">(暂无日志)</span>')}function x(){const e=document.getElementById("duanju-log-count");if(!e)return;const t=y.stats();e.innerHTML=`共 ${y.count()} 条 · <span style="color:${h.INFO};">I:${t.INFO}</span> <span style="color:${h.OK};">O:${t.OK}</span> <span style="color:${h.WARN};">W:${t.WARN}</span> <span style="color:${h.ERROR};">E:${t.ERROR}</span> <span style="color:${h.DEBUG};">D:${t.DEBUG}</span>`}
const _=new Map,v=new Set,w=new Set;// 已通过 SSR source 精确捕获的 ep，Hook 不再写入
function $(e){if(!e||!e.url)return;const t=e.ep||1;if(w.has(t))return void y.debug(`第${u(t)}集 已有 SSR source，忽略 Hook: ${String(e.url).slice(0,60)}…`);_.has(t)||_.set(t,[]);const n=_.get(t);if(!(n.indexOf(e.url)>=0)){n.push(e.url),v.has(t)?y.debug(`第${u(t)}集 追加 m3u8 (${e.source||"?"})`):(v.add(t),y.ok(`🎯 第${u(t)}集 捕获 m3u8 (${e.source||"?"})`));try{window.dispatchEvent(new CustomEvent("huanggua:m3u8",{detail:{ep:t,url:e.url}}))}catch(e){}}}
function S(e,t,n){if(!e||!t)return!1;const o=function(e){if(!e)return null;try{const t=e.querySelectorAll("video source[src]");for(let e=0;e<t.length;e++){const n=t[e].getAttribute("src")||"";if(n&&/^https?:\/\//i.test(n)&&/\.m3u8/i.test(n))return n}const n=e.querySelectorAll("video[src]");for(let e=0;e<n.length;e++){const t=n[e].getAttribute("src")||"";if(t&&/^https?:\/\//i.test(t)&&/\.m3u8/i.test(t))return t}}catch(e){}return null}(e);if(!o)return!1;const r=_.has(t)&&_.get(t).length>0;w.add(t),_.set(t,[o]),v.add(t),r?y.ok(`第${u(t)}集 ★ SSR source 覆盖 Hook 结果（${n||"doc"}）`):y.ok(`🎯 第${u(t)}集 SSR source 精确捕获（${n||"doc"}）`);try{window.dispatchEvent(new CustomEvent("huanggua:m3u8",{detail:{ep:t,url:o}}))}catch(e){}return!0}window.addEventListener("huanggua:hook",e=>$(e.detail)),window.addEventListener("message",e=>{const t=e.data;t&&t.__huanggua_m3u8_capture__&&$(t.__huanggua_m3u8_capture__)}),setTimeout(()=>{window.__huanggua_captured&&window.__huanggua_captured.forEach($)},100);
let M=null;function T(){const e=document.getElementById("duanju-status-box");if(!e||"none"===e.style.display)return;const t=k(),n=[`URL          : ${location.href}`,`isRunning    : ${r}`,`shouldStop   : ${i.shouldStop}`,"meta         : "+(t?"✅ 已解析":"❌ 未找到")];t&&n.push(`  id=${t.id} | total=${t.total} | ep=${t.currentEp}`),n.push(`捕获集数     : ${_.size}`),n.push(`SSR精确集数  : ${w.size}`),n.push("--- Hook 状态 ---"),n.push("XHR : ✅   fetch : ✅"),_.size&&(n.push("--- 已捕获 ---"),Array.from(_.keys()).sort((e,t)=>e-t).forEach(e=>{const t=w.has(e)?"★":" ";n.push(` ${t}第${u(e)}集: ${_.get(e).length} 个`)})),e.textContent=n.join("\n")}
function k(){const e=t();if(!e)return null;let n=0,o="",r=e.ep;
try{const e=document.body&&(document.body.dataset.history||document.body.getAttribute("data-history"))||"";if(e){const t=JSON.parse(e);t.title&&(o=String(t.title)),t.total&&(n=parseInt(t.total,10)||0),t.ep&&(r=parseInt(t.ep,10)||r)}}catch(e){}
if(!n)try{const e=document.querySelectorAll("[data-web-play-ep-grid] a[data-ep-id]");e.length&&(n=e.length)}catch(e){}
if(!o)try{const e=document.querySelector(".hg-web-play__title, h1");e&&(o=e.textContent.trim())}catch(e){}return n||(n=r),{id:e.id,total:n,currentEp:r,name:o}}
let R=[],j=null;function I(){return R}function A(e,t){if(R=e||[],t){j&&(clearTimeout(j),j=null);try{GM_setValue("huanggua_current",JSON.stringify(R))}catch(e){}}else j||(j=setTimeout(()=>{j=null;try{GM_setValue("huanggua_current",JSON.stringify(R))}catch(e){}},800))}
function O(e,t){return e.map(e=>{const o=n(t.id,e.ep),r=e.urls&&e.urls.length?e.urls.slice():e.url?[e.url]:[];return{url:o,title:`第${u(e.ep)}集`,timestamp:e.ep,epInfo:{start:e.ep,end:e.ep},baseTitle:t.name,videos:r,_error:e.error||(r.length?null:"未捕获")}})}
function D(e,t,n){const o=function(){let e=document.getElementById("duanju-ctxmenu");return e||(e=document.createElement("div"),e.id="duanju-ctxmenu",e.style.cssText="position:fixed;z-index:2147483647;background:#27272a;color:#e4e4e7;border:1px solid #3f3f46;border-radius:6px;padding:4px 0;min-width:240px;box-shadow:0 10px 30px rgba(0,0,0,0.65);font:12px/1.5 ui-monospace,Menlo,monospace;display:none;user-select:none;",document.body.appendChild(e),document.addEventListener("click",()=>{e.style.display="none"},!0),document.addEventListener("contextmenu",t=>{t.target.closest("#duanju-ctxmenu")||(e.style.display="none")},!0),document.addEventListener("scroll",()=>{e.style.display="none"},!0),window.addEventListener("blur",()=>{e.style.display="none"}),document.addEventListener("keydown",t=>{"Escape"===t.key&&(e.style.display="none")}),e)}();o.innerHTML=n.map((e,t)=>`<div class="duanju-ctx-item" data-idx="${t}" style="padding:6px 14px;cursor:pointer;white-space:nowrap;">${s(e.label)}</div>`).join(""),o.style.display="block",o.style.left="0px",o.style.top="0px";const r=o.getBoundingClientRect();let a=e,i=t;a+r.width>window.innerWidth-4&&(a=window.innerWidth-r.width-8),i+r.height>window.innerHeight-4&&(i=window.innerHeight-r.height-8),a<4&&(a=4),i<4&&(i=4),o.style.left=a+"px",o.style.top=i+"px",o.querySelectorAll(".duanju-ctx-item").forEach(e=>{e.onmouseenter=()=>e.style.background="#3f3f46",e.onmouseleave=()=>e.style.background="transparent",e.onclick=t=>{t.stopPropagation();const r=+e.dataset.idx;try{n[r].onClick()}catch(e){console.error(e)}o.style.display="none"}})}function U(e,t,n){return[{label:"📋 复制 m3u8 地址",onClick:()=>p(e).then(()=>L("✅ 已复制 m3u8 地址"))},{label:"📋 复制文件名",onClick:()=>p(t+".ts").then(()=>L("✅ 已复制文件名"))},{label:"📋 复制 Fluent-M3U8 条目（3 字段）",onClick:()=>p(X(t,e,n)).then(()=>L("✅ 已复制 Fluent-M3U8"))},{label:"📋 复制 yt-dlp 命令（备用）",onClick:()=>p(function(e,t,n){const r=o.SAVE_DIR?o.SAVE_DIR.replace(/\\/g,"/"):"",a=[`yt-dlp "${c(e)}"`];a.push(`-o "${c((t||"video")+".%(ext)s")}"`),r&&a.push(`-P "${c(r)}"`);o.EMBED_REFERER&&a.push(`--referer "${c(n||location.href)}"`);o.EMBED_USER_AGENT&&a.push(`--user-agent "${c(o.USER_AGENT)}"`);if(o.EMBED_COOKIE){const e=document.cookie||"";e&&a.push(`--add-header "Cookie: ${c(e)}"`)}o.EMBED_ORIGIN&&a.push(`--add-header "Origin: ${c(location.origin)}"`);return a.join(" ")}
(e,t,n)).then(()=>L("✅ 已复制 yt-dlp 命令"))},{label:"🌐 在新标签页打开",onClick:()=>{window.open(e,"_blank")}}]}
function C(){let e=document.getElementById("duanju-panel");if(e)return e;var t;e=document.createElement("div"),e.id="duanju-panel",e.style.cssText="position:fixed;top:12px;right:12px;z-index:2147483646;width:780px;max-width:94vw;max-height:90vh;overflow:auto;background:#18181b;color:#e4e4e7;font:12px/1.55 ui-monospace,Menlo,monospace;padding:14px;border-radius:10px;box-shadow:0 12px 48px rgba(0,0,0,0.75);border:1px solid #3f3f46;",e.innerHTML=`\n                <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">\n                    <b style="color:#fff;font-size:13px;">⚡ 黄瓜短剧 · Fluent-M3U8 三字段</b>\n                    <button id="duanju-close" style="padding:3px 10px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:4px;">✕</button>\n                </div>\n                <div style="margin-bottom:10px;display:flex;align-items:center;flex-wrap:wrap;gap:8px;">\n                    <button id="duanju-start" style="padding:8px 18px;cursor:pointer;background:#2563eb;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🚀 并发深度爬取</button>\n                    <button id="duanju-current" style="padding:8px 18px;cursor:pointer;background:#7c3aed;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🎬 抓取当前页</button>\n                    <button id="duanju-stop" style="padding:8px 12px;cursor:pointer;background:#dc2626;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;display:none;">⏹ 停止</button>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-referer" type="checkbox" ${o.EMBED_REFERER?"checked":""}> Referer</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-ua" type="checkbox" ${o.EMBED_USER_AGENT?"checked":""}> UA</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cookie" type="checkbox" ${o.EMBED_COOKIE?"checked":""}> Cookie</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-origin" type="checkbox" ${o.EMBED_ORIGIN?"checked":""}> Origin</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cdnauth" type="checkbox" ${o.EMBED_CDN_AUTH?"checked":""}> x-cdn-auth</label>\n                    <span id="duanju-start-hint" style="color:#71717a;font-size:11px;flex-basis:100%;">就绪 · 并发=${o.IFRAME_CONCURRENCY} · 单集超时=${o.IFRAME_TIMEOUT_MS/1e3}s · SSR source 直读</span>\n                </div>\n                <div style="margin-bottom:10px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;flex:1;min-width:280px;">保存目录:\n                        <input id="duanju-savedir" type="text" value="${o.SAVE_DIR}" style="flex:1;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:4px 8px;font:inherit;">\n                    </label>\n                    <span style="color:#71717a;font-size:11px;">字段: <b style="color:#22d3ee;">name|url|完整请求</b></span>\n                </div>\n                <div id="duanju-auth-info" style="margin-bottom:10px;padding:6px 10px;background:#422006;border:1px solid #854d0e;border-radius:5px;color:#fbbf24;font-size:11px;line-height:1.5;"></div>\n                <div style="display:flex;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">\n                    <button id="duanju-copy-m3u8" style="padding:6px 16px;cursor:pointer;background:#0891b2;color:#fff;border:none;border-radius:5px;font-weight:bold;font-size:12px;">📋 复制 Fluent-M3U8</button>\n                    <button id="duanju-preview" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">预览</button>\n                    <button id="duanju-log-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📜 日志</button>\n                    <button id="duanju-debug-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#a1a1aa;border:none;border-radius:5px;">🐛 Debug: OFF</button>\n                    <button id="duanju-status-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📊 状态</button>\n                </div>\n                <div id="duanju-aux-bar" style="display:none;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">\n                    <button id="duanju-log-copy" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📋 复制日志</button>\n                    <button id="duanju-log-download" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">💾 下载</button>\n                    <button id="duanju-log-clear" style="padding:5px 12px;cursor:pointer;background:#7f1d1d;color:#e4e4e7;border:none;border-radius:5px;">🗑 清空日志</button>\n                    <label style="color:#a1a1aa;font-size:11px;cursor:pointer;"><input id="duanju-autoscroll" type="checkbox" checked> 自动滚动</label>\n                    <span id="duanju-log-count" style="color:#71717a;font-size:11px;align-self:center;"></span>\n                </div>\n                <div id="duanju-status" style="color:#a1a1aa;margin-bottom:6px;">就绪</div>\n                <div id="duanju-progress" style="display:none;margin-bottom:10px;">\n                    <div style="height:6px;background:#27272a;border-radius:3px;overflow:hidden;">\n                        <div id="duanju-progress-bar" style="height:100%;width:0%;background:linear-gradient(90deg,#2563eb,#16a34a);transition:width 0.15s;"></div>\n                    </div>\n                </div>\n                <div id="duanju-summary" style="margin-bottom:10px;color:#a1a1aa;"></div>\n                <div id="duanju-list"></div>\n                <pre id="duanju-preview-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:300px;overflow:auto;color:#4ade80;font-size:11px;white-space:pre-wrap;word-break:break-all;"></pre>\n                <pre id="duanju-log-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:360px;overflow:auto;font-size:11px;white-space:pre-wrap;word-break:break-all;line-height:1.5;"></pre>\n                <pre id="duanju-status-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:280px;overflow:auto;color:#67e8f9;font-size:11px;white-space:pre-wrap;word-break:break-all;line-height:1.5;"></pre>\n            `,document.body.appendChild(e),(t=e.querySelector("#duanju-list"))&&!t.__duanjuCtxBound&&(t.__duanjuCtxBound=!0,t.addEventListener("contextmenu",e=>{const t=e.target.closest(".duanju-video-row");if(!t)return;e.preventDefault(),e.stopPropagation();const n=t.dataset.videoUrl||"",o=t.dataset.videoName||"video",r=t.dataset.videoReferer||location.href;n&&D(e.clientX,e.clientY,U(n,o,r))})),F(),N(),e.querySelector("#duanju-close").onclick=()=>e.remove(),e.querySelector("#duanju-start").onclick=()=>Y(),e.querySelector("#duanju-stop").onclick=()=>{i.shouldStop=!0,y.warn("用户请求停止"),L("⏹ 已请求停止")},e.querySelector("#duanju-current").onclick=()=>{setTimeout(()=>{try{J()}catch(e){L("❌ "+e.message)}},0)},e.querySelector("#duanju-referer").onchange=e=>{o.EMBED_REFERER=e.target.checked},e.querySelector("#duanju-ua").onchange=e=>{o.EMBED_USER_AGENT=e.target.checked},e.querySelector("#duanju-cookie").onchange=e=>{o.EMBED_COOKIE=e.target.checked},e.querySelector("#duanju-origin").onchange=e=>{o.EMBED_ORIGIN=e.target.checked},e.querySelector("#duanju-cdnauth").onchange=e=>{o.EMBED_CDN_AUTH=e.target.checked,N()},e.querySelector("#duanju-savedir").oninput=e=>{o.SAVE_DIR=e.target.value.trim()},e.querySelector("#duanju-copy-m3u8").onclick=()=>{const e=I();if(!e.length)return void alert("还没有爬取结果");const t=H(e);t.length?p(V(t)).then(()=>L("✅ 已复制 Fluent-M3U8（3 字段）")):alert("没有可导出的 m3u8 地址")},e.querySelector("#duanju-preview").onclick=()=>{const t=e.querySelector("#duanju-preview-box");if("block"===t.style.display)return void(t.style.display="none");const n=I(),r=q(n,o.M3U8_OUTPUT_SUFFIX),a=V(H(n));t.textContent=`[保存目录] ${o.SAVE_DIR}\n[格式] Fluent-M3U8 3 字段：name|url|完整请求\n[第6字段] 本网站无 x-cdn-auth，留空\n[去重规则] 每集仅 1 条；跨集重复以第一条为准\n━━━ ${r} ━━━\n\n`+(a||"(空)"),t.style.display="block"};const n=e.querySelector("#duanju-aux-bar"),r=e.querySelector("#duanju-log-box"),a=e.querySelector("#duanju-status-box"),l=e.querySelector("#duanju-log-toggle"),s=e.querySelector("#duanju-debug-toggle"),c=e.querySelector("#duanju-status-toggle");function u(){n.style.display="block"===r.style.display||"block"===a.style.display?"flex":"none"}l.onclick=()=>{const e="block"!==r.style.display;r.style.display=e?"block":"none",l.style.background=e?"#1e3a8a":"#3f3f46",u(),e&&(E(),x())},s.onclick=()=>{const e=!y.debugEnabled;y.setDebug(e),s.textContent="🐛 Debug: "+(e?"ON":"OFF"),s.style.color=e?"#4ade80":"#a1a1aa",s.style.background=e?"#14532d":"#3f3f46"},c.onclick=()=>{const e="block"!==a.style.display;a.style.display=e?"block":"none",c.style.background=e?"#1e3a8a":"#3f3f46",u(),e&&(T(),M||(M=setInterval(T,500)))},e.querySelector("#duanju-log-copy").onclick=()=>{const e=y.toText();e?p(e).then(()=>L("✅ 日志已复制")):alert("暂无日志")},e.querySelector("#duanju-log-download").onclick=()=>{const e=y.toText();if(!e)return void alert("暂无日志");const t=new Blob([e],{type:"text/plain;charset=utf-8"}),n=URL.createObjectURL(t),o=new Date,r=e=>String(e).padStart(2,"0"),a=`huanggua_log_${o.getFullYear()}${r(o.getMonth()+1)}${r(o.getDate())}_${r(o.getHours())}${r(o.getMinutes())}${r(o.getSeconds())}.txt`,i=document.createElement("a");i.href=n,i.download=a,document.body.appendChild(i),i.click(),setTimeout(()=>{URL.revokeObjectURL(n),i.remove()},1e3)},e.querySelector("#duanju-log-clear").onclick=()=>{confirm("确定清空所有日志？")&&(y.clear(),y.info("日志已清空"))};const d=e.querySelector("#duanju-autoscroll");return d.checked=y.autoScroll,d.onchange=e=>y.setAutoScroll(e.target.checked),e}function N(){const e=document.getElementById("duanju-auth-info");e&&(e.style.background="#422006",e.style.borderColor="#854d0e",e.style.color="#fbbf24",e.innerHTML="ℹ️ 黄瓜短剧无 x-cdn-auth 头，第 3 字段留空（保持 3 字段结构）· SSR source 直读 + 每集仅 1 条")}function L(e){const t=document.getElementById("duanju-status");t&&(t.textContent=e)}function B(e,t){const n=document.getElementById("duanju-progress"),o=document.getElementById("duanju-progress-bar");n&&o&&(n.style.display="block",o.style.width=(t>0?Math.round(100*e/t):0)+"%")}function F(){const e=document.getElementById("duanju-progress");e&&(e.style.display="none")}function P(e){const t=document.getElementById("duanju-start"),n=document.getElementById("duanju-current"),r=document.getElementById("duanju-stop"),a=document.getElementById("duanju-start-hint");t&&(e?(t.disabled=!0,t.textContent="⏳ 爬取中...",t.style.background="#525252",n&&(n.disabled=!0,n.style.opacity="0.5"),r&&(r.style.display="inline-block"),a&&(a.textContent="正在并发加载 iframe 并读取 SSR source…")):(t.disabled=!1,t.textContent="🚀 并发深度爬取",t.style.background="#2563eb",n&&(n.disabled=!1,n.style.opacity="1"),r&&(r.style.display="none"),a&&(a.textContent=`就绪 · 并发=${o.IFRAME_CONCURRENCY} · 单集超时=${o.IFRAME_TIMEOUT_MS/1e3}s · SSR source 直读`),F()))}
function q(e,t=""){const n=function(e){if(!e)return"untitled";let t=String(e).replace(/[<>:"/\\|?*\x00-\x1F]/g,"_").replace(/\s+/g," ").replace(/^[\s.]+|[\s.]+$/g,"").trim();return/^(CON|PRN|AUX|NUL|COM\d|LPT\d)$/i.test(t)&&(t="_"+t),t.length>80&&(t=t.slice(0,80).trim()),t||"untitled"}(function(e){const t=e.map(e=>(e.baseTitle||"").trim()).filter(Boolean);if(!t.length)return"黄瓜短剧";let n=t[0];for(let e=1;e<t.length;e++){let o=0;for(;o<n.length&&o<t[e].length&&n[o]===t[e][o];)o++;if(n=n.slice(0,o).trim(),!n)break}return n=n.replace(/[\s\-_·,，。.、:：]+$/,""),n&&n.length>=2?n:t[0]}(e));return n+(t||"")+o.OUTPUT_EXT}function G(e){const t=e.baseTitle||"",n=`第${u(e.seq)}集`,o=e.original||n;return t?`${t} ${o}`:o}
function H(e){const t=[],n=new Set;for(const o of e){const e=(o.videos||[]).filter(d);if(!e.length)continue;const r=o.epInfo&&o.epInfo.start||o.timestamp||0,a=e[0];if(n.has(a)){y.debug(`第${u(r)}集 URL 已被前面集使用，跳过: ${a.slice(0,60)}…`);continue}e.length>1&&y.debug(`第${u(r)}集 有 ${e.length} 条 URL，只取第一条`),n.add(a);const i=o.url||location.href,l=o.baseTitle||"",s={url:a,seq:r>0?r:1,original:r>0?`第${u(r)}集`:"",baseTitle:l,referer:i,name:""};s.name=G(s),t.push(s)}return t}
function z(e,t){const n=[];let r=null;try{r=new URL(e||location.href,location.href)}catch(e){}n.push("GET "+(r?r.href:e||"")+" HTTP/1.1"),r&&n.push("Host: "+r.host),n.push("Referer: "+(t||location.href));try{n.push("User-Agent: "+(o.USER_AGENT||navigator.userAgent||""))}catch(e){}try{const e=document.cookie||"";e&&n.push("Cookie: "+e)}catch(e){}try{n.push("Origin: "+location.origin)}catch(e){}
try{if("function"==typeof getFingerprintHeaders){const t=getFingerprintHeaders(e);for(const e in t)null!=t[e]&&""!==t[e]&&n.push(e+": "+t[e])}}catch(e){}
try{{const e=null;e&&e.key&&e.value&&n.push(e.key+": "+e.value)}}catch(e){}return n.join("; ")}function X(e,t,n){const r={name:g(e||"video"),url:g(t),referer:o.EMBED_REFERER?g(n||location.href):"",ua:o.EMBED_USER_AGENT?g(o.USER_AGENT):"",cookie:o.EMBED_COOKIE?f():"","full-request":z(t,n)};return o.M3U8_FIELDS.map(e=>null!=r[e]?String(r[e]):"").join(o.M3U8_FIELD_SEP)}function V(e){return e.map(e=>X(e.name,e.url,e.referer)).join("\n")}function W(e){const t=document.getElementById("duanju-list"),n=document.getElementById("duanju-summary");if(!t)return;const r=H(e),a=new Map;r.forEach(e=>a.set(e.url,e));const i=new Map;r.forEach(e=>{i.has(e.seq)||i.set(e.seq,[]),i.get(e.seq).push(e.url)});const l=e.length?q(e,o.M3U8_OUTPUT_SUFFIX):"—";let c="";e.forEach((e,t)=>{c+='<div style="margin-bottom:12px;padding-bottom:10px;border-bottom:1px solid #27272a;">';const n=e.epInfo&&e.epInfo.start||e.timestamp||t+1,o=i.get(n)||[],r=o[0]&&a.get(o[0])?.name||e.title,l=o.length?"✅":e._error?"❌":"⏳";if(c+=`<div style="color:#fbbf24;font-weight:bold;">${l} [${t+1}] ${s(r)}</div>`,o.length)o.forEach(t=>{const n=a.get(t),o=n?n.name+".ts":"video.ts",r=n&&n.referer||e.url||location.href;c+=`<div class="duanju-video-row" data-video-url="${s(t)}" data-video-name="${s(n?n.name:"video")}" data-video-referer="${s(r)}" style="margin-left:6px;word-break:break-all;cursor:context-menu;padding:2px 4px;">\n                            <span style="color:#22d3ee;font-weight:bold;">${s(o)}</span>\n                            <div style="color:#4ade80;margin-left:6px;">${s(t)}</div>\n                        </div>`});else{const t=(e.videos||[]).filter(d).length>0?"URL 已被前面集使用":e._error||"未捕获 m3u8";c+=`<div style="color:#f87171;margin-left:6px;font-size:11px;">❌ ${s(t)}</div>`}c+="</div>"}),t.innerHTML=c;const u=new Set(r.map(e=>e.url)),p=e.filter(e=>(e.videos||[]).some(e=>u.has(e))).length,g=e.length-p;n.innerHTML=`\n                <span style="color:#4ade80;">✓ ${p}</span> /\n                <span style="color:#f87171;">✗ ${g}</span> · 共 ${e.length} 集 ·\n                <span style="color:#22d3ee;">${r.length}</span> 条<br>\n                <span style="color:#e4e4e7;">📄 文件名: </span><span style="color:#22d3ee;">${s(l)}</span>\n                <span style="color:#71717a;">(${r.length} 行 · 3 字段 · 每集仅 1 条)</span>\n            `,A(e,!1),x()}
async function K(e,t){if(i.shouldStop)return;if(_.has(e)&&_.get(e).length>0)return void y.info(`第${u(e)}集 ✅ 已捕获，跳过`);const r=n(t,e);y.info(`📺 第${u(e)}集 加载中…`);const a=document.createElement("iframe");a.style.cssText="position:fixed;left:0;top:0;width:2px;height:2px;opacity:0.01;pointer-events:none;border:0;z-index:-1;",a.setAttribute("allow","autoplay"),a.src=r,document.body.appendChild(a);let s=null;try{await new Promise(e=>{let t=!1;const n=()=>{t||(t=!0,e())};a.onload=n,a.onerror=n,setTimeout(n,o.IFRAME_TIMEOUT_MS)}),await l(o.IFRAME_SETTLE_MS);let t=null;try{t=a.contentDocument||a.contentWindow&&a.contentWindow.document}catch(t){y.debug(`第${u(e)}集 读取 iframe document 失败: ${t.message}`)}if(S(t,e,"iframe"));else{y.debug(`第${u(e)}集 SSR source 未命中，回退 Hook`);const t=new Promise(t=>{s=n=>{n.detail&&n.detail.ep===e&&t("captured")},window.addEventListener("huanggua:m3u8",s),_.has(e)&&_.get(e).length>0&&t("captured")});if(await Promise.race([t,l(2e3).then(()=>"timeout")]),_.has(e)&&_.get(e).length>1){const t=_.get(e).length;_.set(e,[_.get(e)[0]]),y.warn(`第${u(e)}集 Hook 捕获 ${t} 条，截断为 1 条`)}_.has(e)&&_.get(e).length>0?y.ok(`第${u(e)}集 ✅ 捕获（Hook 兜底）`):y.warn(`第${u(e)}集 ⚠️ 未捕获（可能选集未发布或已被删除）`)}}finally{s&&window.removeEventListener("huanggua:m3u8",s);try{a.remove()}catch(e){}}}
async function Y(){if(r)return;C(),N();const e=k();if(!e)return y.error("无法从页面解析剧集信息（/video/{id}/）"),void L("❌ 无法获取剧集信息");e.total<=1&&y.warn("总集数解析为 1，可能页面选集未加载完成，请稍后重试"),
S(document,e.currentEp,"main");
for(const[e,t]of _)t.length>1&&!w.has(e)&&(y.debug(`第${u(e)}集 清理 ${t.length} 条 → 1 条`),_.set(e,[t[0]]));y.info("══════════════════════════════════════"),y.info(`🚀 并发深度爬取 | ${e.name} | id=${e.id} | 总集数=${e.total}`),y.info(`并发=${o.IFRAME_CONCURRENCY} · 单集超时=${o.IFRAME_TIMEOUT_MS/1e3}s`),y.info("输出：Fluent-M3U8 3 字段 | 策略：SSR source 直读 → Hook 兜底 → 每集单条"),r=!0,i.shouldStop=!1,P(!0),B(0,e.total),window.__huanggua_captured&&window.__huanggua_captured.forEach($);const t=performance.now();let n=0;for(let t=1;t<=e.total;t++)_.has(t)&&_.get(t).length>0&&n++;n>0&&y.info(`已有 ${n} 集已捕获，自动跳过`);let a=n;B(a,e.total);const l=[];for(let t=1;t<=e.total;t++)_.has(t)&&_.get(t).length>0||l.push(async()=>{i.shouldStop||(await K(t,e.id),a++,B(a,e.total),L(`⚡ ${a}/${e.total} · 第${u(t)}集完成`))});await async function(e,t){const n=new Set;for(const o of e){if(i.shouldStop)break;const e=Promise.resolve().then(()=>o());let r;r=e.finally(()=>n.delete(r)),n.add(r),n.size>=t&&await Promise.race(n)}await Promise.allSettled(Array.from(n))}(l,o.IFRAME_CONCURRENCY);const s=[];for(let t=1;t<=e.total;t++){const e=(_.get(t)||[]).filter(d),n=[];e.forEach(e=>{n.indexOf(e)<0&&n.push(e)}),s.push({ep:t,url:n[0]||null,urls:n,error:n.length?null:"未捕获"})}const c=O(s,e);W(c),A(c,!0);const p=s.filter(e=>e.url).length,g=s.length-p,f=((performance.now()-t)/1e3).toFixed(1);y.info("──────────────────────────────────────"),y.info(`📊 汇总: 成功 ${p} / 失败 ${g} / 总计 ${s.length} · 用时 ${f}s`),y.info(`🎯 SSR source: ${w.size} 集 · Hook 兜底: ${_.size-w.size} 集`),y.info("══════════════════════════════════════"),L(`✅ 完成 · ${p}/${s.length} 集 · 用时 ${f}s`),r=!1,P(!1),i.shouldStop=!1}function J(){if(a)return;a=!0,setTimeout(()=>{a=!1},500),C();const e=k();if(!e)return void alert("无法获取剧集信息");const t=e.currentEp;S(document,t,"main");const n=(_.get(t)||[]).filter(d);if(!n.length)return y.warn(`当前页 第${t}集 尚未捕获 m3u8，请等待视频加载`),void L("⚠️ 等待 SSR source 出现");const o=O([{ep:t,url:n[0],urls:[n[0]],error:null}],e);W(o),A(o,!0),y.ok(`抓取当前页 · 第${t}集 · 1 个 m3u8`),L(`✅ 当前页第${t}集已提取`)}
function Q(){if(!document.body)return void setTimeout(Q,100);y.load(),C();const e=document.getElementById("duanju-debug-toggle");e&&(e.textContent="🐛 Debug: "+(y.debugEnabled?"ON":"OFF"),e.style.color=y.debugEnabled?"#4ade80":"#a1a1aa",e.style.background=y.debugEnabled?"#14532d":"#3f3f46");const n=document.getElementById("duanju-autoscroll");n&&(n.checked=y.autoScroll);
try{const e=t();e&&S(document,e.ep,"main")}catch(e){}y.info(`面板已就绪 | ${location.host}${location.pathname}`),L("就绪，等待页面加载...");let o=0;const r=setInterval(()=>{o++;const e=k();e&&e.total>0?(clearInterval(r),N(),y.info(`页面就绪 | ${e.name} | id=${e.id} | 共 ${e.total} 集 | 当前第 ${e.currentEp} 集`),L(`就绪 · ${e.name} · 共 ${e.total} 集`)):o>100&&(clearInterval(r),y.warn("页面 meta 加载超时"),L("⚠️ 页面 meta 加载超时"))},100)}GM_registerMenuCommand("🎬 抓取当前页视频",()=>{C();try{J()}catch(e){alert("失败: "+e.message)}}),GM_registerMenuCommand("🚀 并发深度爬取",()=>{C(),Y()}),GM_registerMenuCommand("🐛 切换 Debug 模式",()=>{C(),y.setDebug(!y.debugEnabled);const e=document.getElementById("duanju-debug-toggle");e&&(e.textContent="🐛 Debug: "+(y.debugEnabled?"ON":"OFF"),e.style.color=y.debugEnabled?"#4ade80":"#a1a1aa",e.style.background=y.debugEnabled?"#14532d":"#3f3f46")}),GM_registerMenuCommand("📜 导出日志到剪贴板",()=>{C();const e=y.toText();e?p(e).then(()=>alert("日志已复制（"+y.count()+" 条）")):alert("暂无日志")}),"loading"===document.readyState?document.addEventListener("DOMContentLoaded",Q):Q()}(),
(/(?:^|\.)huangguoai\.com$/.test(e)||/(?:^|\.)huangguoac\.com$/.test(e)||"ys8y.qxeylvrkf.cc"===e)&&function(){const e=(()=>{try{return window.top===window.self}catch(e){return!1}})();
if(function(){const t="__huangguo_hook_v24__";if(!window[t]){window[t]=!0;try{const e=window.XMLHttpRequest;if(e&&e.prototype){const t=e.prototype.open;e.prototype.open=function(e,n){try{this.__hg_req_url=String(n||"")}catch(e){}return t.apply(this,arguments)};const n=e.prototype.send;e.prototype.send=function(){try{this.addEventListener("loadend",function(){try{const e=(this.getResponseHeader&&this.getResponseHeader("Content-Type")||"").toLowerCase(),t=this.__hg_req_url||"";(o(t)||/mpegurl|m3u8/.test(e))&&r(t,"xhr")}catch(e){}})}catch(e){}return n.apply(this,arguments)}}}catch(e){}try{if("function"==typeof window.fetch){const e=window.fetch;window.fetch=function(t,n){let a="";try{a="string"==typeof t?t:t&&t.url||""}catch(e){}const i=e.apply(this,arguments);try{i.then(function(e){try{const t=(e.headers&&e.headers.get("Content-Type")||"").toLowerCase();(o(a)||/mpegurl|m3u8/.test(t))&&r(a,"fetch")}catch(e){}return e}).catch(function(){})}catch(e){}return i}}}catch(e){}try{const e=Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype,"src");e&&e.set&&e.configurable&&Object.defineProperty(HTMLMediaElement.prototype,"src",{configurable:!0,get:e.get,set:function(t){try{o(t)&&r(t,"video-src")}catch(e){}return e.set.call(this,t)}})}catch(e){}
if(!e){const e=()=>{try{document.querySelectorAll("video").forEach(e=>{try{e.src||e.currentSrc?e.paused&&(e.muted=!0,e.play().catch(()=>{})):(e.muted=!0,e.play().catch(()=>{}))}catch(e){}}),document.querySelectorAll(".xgplayer-start, .xgplayer-play, [data-play-btn], [data-play-trigger], [data-xg-play]").forEach(e=>{try{e&&!e.disabled&&e.click()}catch(e){}})}catch(e){}};setTimeout(e,500),setTimeout(e,1200),setTimeout(e,2500),setTimeout(e,4500)}}function n(){const e=location.pathname.match(/\/ep-(\d+)\//);if(e)return parseInt(e[1],10);try{const e=new URLSearchParams(location.search),t=e.get("ep")||e.get("from");if(t&&/^\d+$/.test(t))return parseInt(t,10)}catch(e){}return 1}function o(e){if(!e)return!1;const t=String(e);return/\.m3u8(?:[?#]|$)/i.test(t)||/[?&](?:type|format)=m3u8/i.test(t)||/\/m3u8(?:\/|\?|$)/i.test(t)||/^https?:\/\/ys8y\.qxeylvrkf\.cc(?:\/|$)/i.test(t)||/^https?:\/\/yd-lphu-hls\.tjyyjk\.cn(?:\/|$)/i.test(t)}function r(t,r){try{if(!o(t))return;const a=String(t);if(window.__huangguo_captured=window.__huangguo_captured||[],window.__huangguo_captured.some(e=>e.url===a))return;const i={url:a,ts:Date.now(),ep:n(),source:r||"unknown",_sent:!1};if(window.__huangguo_captured.push(i),!e){try{window.top.postMessage({__huangguo_m3u8_capture__:i},"*"),i._sent=!0}catch(e){}return}try{window.dispatchEvent(new CustomEvent("huangguo:hook",{detail:i}))}catch(e){}}catch(e){}}}(),!e)return void setInterval(function(){const e=window.__huangguo_captured;if(e)for(let t=0;t<e.length;t++){const n=e[t];if(!n._sent)try{window.top.postMessage({__huangguo_m3u8_capture__:n},"*"),n._sent=!0}catch(e){}}},1e3);
const t={IFRAME_CONCURRENCY:3,IFRAME_TIMEOUT_MS:6e3,IFRAME_GRACE_MS:400,SAVE_DIR:"E:/Downloads",OUTPUT_EXT:".txt",M3U8_OUTPUT_SUFFIX:"_m3u8",PAD_WIDTH:2,M3U8_FIELDS:["name","url","full-request"],M3U8_FIELD_SEP:"#",EMBED_REFERER:!0,EMBED_USER_AGENT:!0,EMBED_COOKIE:!0,EMBED_ORIGIN:!0,EMBED_CDN_AUTH:!0,USER_AGENT:navigator.userAgent||"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/154.0.0.0 Safari/537.36",LOG_MAX_MEM:2e3,LOG_MAX_PERSIST:500};let n=!1,o=!1;const r={shouldStop:!1},a=e=>new Promise(t=>setTimeout(t,e));
function i(e){return String(null==e?"":e).replace(/[&<>"']/g,e=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[e]))}function l(e){return String(null==e?"":e).replace(/"/g,'\\"')}function s(e){return String(e).padStart(t.PAD_WIDTH,"0")}function c(e){if(!e)return!1;const t=String(e);return/\.m3u8(?:[?#]|$)/i.test(t)||/[?&](?:type|format)=m3u8/i.test(t)||/\/m3u8(?:\/|\?|$)/i.test(t)||/^https?:\/\/ys8y\.qxeylvrkf\.cc(?:\/|$)/i.test(t)||/^https?:\/\/yd-lphu-hls\.tjyyjk\.cn(?:\/|$)/i.test(t)}function u(e){return navigator.clipboard&&navigator.clipboard.writeText?navigator.clipboard.writeText(e):new Promise((t,n)=>{const o=document.createElement("textarea");o.value=e,o.style.cssText="position:fixed;top:-1000px;left:-1000px;opacity:0;",document.body.appendChild(o),o.select();try{document.execCommand("copy"),t()}catch(e){n(e)}document.body.removeChild(o)})}function d(e){return null==e?"":String(e).replace(/\|/g,"%7C").replace(/\r?\n/g," ")}function p(){try{return d(document.cookie||"")}catch(e){return""}}function g(){try{const e=document.getElementById("videoInitialData");if(e){const t=JSON.parse(e.textContent);if(t.cdnAuthKey&&t.cdnAuthValue)return{key:t.cdnAuthKey,value:t.cdnAuthValue}}}catch(e){}return null}function f(e,t){if(!e)return"";const n=e.match(/(\d{3,4})[pP](?:\.m3u8|\?|\/|$)/);if(n)return n[1]+"p";const o=e.match(/[_\-/](1080|720|540|480|360)(?:[_\-/.]|$)/);return o?o[1]+"p":t>0?"v"+(t+1):""}
const h={INFO:"#93c5fd",OK:"#4ade80",WARN:"#fbbf24",ERROR:"#f87171",DEBUG:"#a1a1aa"},y={entries:[],debugEnabled:!1,autoScroll:!0,_saveTimer:null,_fmt(e){const t=new Date(e),n=e=>String(e).padStart(2,"0");return`${t.getFullYear()}-${n(t.getMonth()+1)}-${n(t.getDate())} ${n(t.getHours())}:${n(t.getMinutes())}:${n(t.getSeconds())}`},add(e,n){("DEBUG"!==e||this.debugEnabled)&&(this.entries.push({ts:Date.now(),level:e,msg:String(n)}),this.entries.length>t.LOG_MAX_MEM&&this.entries.splice(0,this.entries.length-t.LOG_MAX_MEM),console.log(`[黄果] [${String(e||"INFO").padEnd(5)}] ${n}`),b(),this._scheduleSave())},info(e){this.add("INFO",e)},ok(e){this.add("OK",e)},warn(e){this.add("WARN",e)},error(e){this.add("ERROR",e)},debug(e){this.add("DEBUG",e)},setDebug(e){this.debugEnabled=!!e;try{GM_setValue("huangguo_debug",!!e)}catch(e){}this.add("INFO","Debug 模式已 "+(e?"开启":"关闭")),b()},setAutoScroll(e){this.autoScroll=!!e;try{GM_setValue("huangguo_autoscroll",!!e)}catch(e){}},_scheduleSave(){this._saveTimer||(this._saveTimer=setTimeout(()=>{this._saveTimer=null,this.save()},1500))},save(){try{GM_setValue("huangguo_logs",JSON.stringify(this.entries.slice(-t.LOG_MAX_PERSIST)))}catch(e){}},load(){try{const e=JSON.parse(GM_getValue("huangguo_logs","[]"));Array.isArray(e)&&(this.entries=e.filter(e=>e&&e.ts&&"string"==typeof e.msg))}catch(e){this.entries=[]}try{this.debugEnabled=!!GM_getValue("huangguo_debug",!1)}catch(e){}try{this.autoScroll=!1!==GM_getValue("huangguo_autoscroll",!0)}catch(e){}},clear(){this.entries=[];try{GM_setValue("huangguo_logs","[]")}catch(e){}b()},toText(){return this.entries.map(e=>`[${this._fmt(e.ts)}] [${String(e.level||"INFO").padEnd(5)}] ${e.msg}`).join("\n")},count(){return this.entries.length},stats(){const e={INFO:0,OK:0,WARN:0,ERROR:0,DEBUG:0};for(const t of this.entries)null!=e[t.level]&&e[t.level]++;return e}};let m=!1;function b(){m||(m=!0,requestAnimationFrame(()=>{m=!1,E(),x()}))}function E(){const e=document.getElementById("duanju-log-box");e&&"none"!==e.style.display&&(y.entries.length?(e.innerHTML=y.entries.map(e=>{const t=h[e.level]||"#e4e4e7";return`<span style="color:#525252;">[${y._fmt(e.ts)}]</span> <span style="color:${t};">[${String(e.level||"INFO").padEnd(5)}]</span> <span style="color:#e4e4e7;">${i(e.msg)}</span>`}).join("\n"),y.autoScroll&&(e.scrollTop=e.scrollHeight)):e.innerHTML='<span style="color:#71717a;">(暂无日志)</span>')}function x(){const e=document.getElementById("duanju-log-count");if(!e)return;const t=y.stats();e.innerHTML=`共 ${y.count()} 条 · <span style="color:${h.INFO};">I:${t.INFO}</span> <span style="color:${h.OK};">O:${t.OK}</span> <span style="color:${h.WARN};">W:${t.WARN}</span> <span style="color:${h.ERROR};">E:${t.ERROR}</span> <span style="color:${h.DEBUG};">D:${t.DEBUG}</span>`}
const _=new Map,v=new Set;function w(e){if(!e||!e.url)return;const t=e.ep||1;_.has(t)||_.set(t,[]);const n=_.get(t);if(!(n.indexOf(e.url)>=0)){n.push(e.url),v.has(t)?y.debug(`第${s(t)}集 追加 m3u8 (${e.source||"?"})`):(v.add(t),y.ok(`🎯 第${s(t)}集 捕获 m3u8 (${e.source||"?"})`));try{window.dispatchEvent(new CustomEvent("huangguo:m3u8",{detail:{ep:t,url:e.url}}))}catch(e){}}}window.addEventListener("huangguo:hook",e=>w(e.detail)),window.addEventListener("message",e=>{const t=e.data;t&&t.__huangguo_m3u8_capture__&&w(t.__huangguo_m3u8_capture__)}),setTimeout(()=>{window.__huangguo_captured&&window.__huangguo_captured.forEach(w)},100);
let $=null;function S(){const e=document.getElementById("duanju-status-box");if(!e||"none"===e.style.display)return;const t=T(),o=[`URL          : ${location.href}`,`isRunning    : ${n}`,`shouldStop   : ${r.shouldStop}`,"meta         : "+(t?"✅ 已解析":"❌ 未找到")];t&&o.push(`  id=${t.id} | total=${t.total} | ep=${t.currentEp}`),o.push(`捕获集数     : ${_.size}`);const a=g();a&&o.push(`x-cdn-auth   : ${a.key} = ${a.value}`),o.push("--- Hook 状态 ---"),o.push("XHR  : ✅   fetch : ✅   video.src : ✅"),_.size&&(o.push("--- 已捕获 ---"),Array.from(_.keys()).sort((e,t)=>e-t).forEach(e=>{o.push(`  第${s(e)}集: ${_.get(e).length} 个`)})),e.textContent=o.join("\n")}function M(){const e=location.pathname.match(/\/ep-(\d+)\//);if(e)return parseInt(e[1],10);try{const e=new URLSearchParams(location.search),t=e.get("ep")||e.get("from");if(t&&/^\d+$/.test(t))return parseInt(t,10)}catch(e){}return 1}function T(){
const e=document.getElementById("videoInitialData");if(e)try{const t=JSON.parse(e.textContent);let n=
function(e){if(!e)return 0;const t=String(e).match(/(\d+)\s*集/);return t?parseInt(t[1],10):0}(t.episode);if(n||(n=Object.keys(t.trackingEpisodes||{}).length),!n){const e=document.querySelectorAll(".hg-play__ep-item[data-ep-id]");e.length&&(n=e.length)}n||(n=1);let o=t.title||t.name||"";o||(o=document.querySelector("h1")?.textContent?.trim()||""),o||(o=document.title.replace(/\s*[-|]\s*黄果短剧.*$/,"").trim());const r=M();return{id:t.id,total:n,currentEp:r,name:o}}catch(e){}
try{const e=document.querySelectorAll('script[type="application/ld+json"]');for(const t of e)try{const e=JSON.parse(t.textContent||"{}"),n=e["@graph"]||(Array.isArray(e)?e:[e]);let o=null,r=null;for(const e of n)e&&e["@type"]&&("TVSeries"===e["@type"]&&(o=e),"WebPage"===e["@type"]&&(r=e));if(!o)continue;const a=location.pathname.match(/\/video\/(\d+)/);if(!a)continue;const i=a[1];let l=parseInt(o.numberOfEpisodes,10)||0;if(!l){const e=document.querySelectorAll("[data-ep-id]");e.length&&(l=e.length)}l||(l=1);let s=o.name||r&&r.name||"";s||(s=document.querySelector("h1")?.textContent?.trim()||""),s||(s=document.title.replace(/\s*[-|]\s*黄果短剧.*$/,"").trim());return{id:i,total:l,currentEp:M(),name:s}}catch(e){}}catch(e){}
try{const e=location.pathname.match(/\/video\/(\d+)/);if(e){const t=document.querySelectorAll("[data-ep-id], .hg-play__ep-item, .hg-web-play__ep").length||1;let n=document.querySelector("h1")?.textContent?.trim()||document.title;return n=n.replace(/\s*[-|]\s*黄果短剧.*$/,"").trim(),{id:e[1],total:t,currentEp:M(),name:n}}}catch(e){}return null}
let k=[],R=null;function j(){return k}function I(e,t){if(k=e||[],t){R&&(clearTimeout(R),R=null);try{GM_setValue("huangguo_current",JSON.stringify(k))}catch(e){}}else R||(R=setTimeout(()=>{R=null;try{GM_setValue("huangguo_current",JSON.stringify(k))}catch(e){}},800))}
function A(e,t){return e.map(e=>{const n=location.origin+"/video/"+t.id+"/"+(1===e.ep?"":"ep-"+e.ep+"/"),o=e.urls&&e.urls.length?e.urls.slice():e.url?[e.url]:[];return{url:n,title:`第${s(e.ep)}集`,timestamp:e.ep,epInfo:{start:e.ep,end:e.ep},baseTitle:t.name,videos:o,_error:e.error||(o.length?null:"未捕获")}})}
function O(e,t,n){const o=function(){let e=document.getElementById("duanju-ctxmenu");return e||(e=document.createElement("div"),e.id="duanju-ctxmenu",e.style.cssText="position:fixed;z-index:2147483647;background:#27272a;color:#e4e4e7;border:1px solid #3f3f46;border-radius:6px;padding:4px 0;min-width:240px;box-shadow:0 10px 30px rgba(0,0,0,0.65);font:12px/1.5 ui-monospace,Menlo,monospace;display:none;user-select:none;",document.body.appendChild(e),document.addEventListener("click",()=>{e.style.display="none"},!0),document.addEventListener("contextmenu",t=>{t.target.closest("#duanju-ctxmenu")||(e.style.display="none")},!0),document.addEventListener("scroll",()=>{e.style.display="none"},!0),window.addEventListener("blur",()=>{e.style.display="none"}),document.addEventListener("keydown",t=>{"Escape"===t.key&&(e.style.display="none")}),e)}();o.innerHTML=n.map((e,t)=>`<div class="duanju-ctx-item" data-idx="${t}" style="padding:6px 14px;cursor:pointer;white-space:nowrap;">${i(e.label)}</div>`).join(""),o.style.display="block",o.style.left="0px",o.style.top="0px";const r=o.getBoundingClientRect();let a=e,l=t;a+r.width>window.innerWidth-4&&(a=window.innerWidth-r.width-8),l+r.height>window.innerHeight-4&&(l=window.innerHeight-r.height-8),a<4&&(a=4),l<4&&(l=4),o.style.left=a+"px",o.style.top=l+"px",o.querySelectorAll(".duanju-ctx-item").forEach(e=>{e.onmouseenter=()=>e.style.background="#3f3f46",e.onmouseleave=()=>e.style.background="transparent",e.onclick=t=>{t.stopPropagation();const r=+e.dataset.idx;try{n[r].onClick()}catch(e){console.error(e)}o.style.display="none"}})}function D(e,n,o){const r=g(),a=[{label:"📋 复制 m3u8 地址",onClick:()=>u(e).then(()=>N("✅ 已复制 m3u8 地址"))},{label:"📋 复制文件名",onClick:()=>u(n+".ts").then(()=>N("✅ 已复制文件名"))},{label:"📋 复制 Fluent-M3U8 条目（3 字段）",onClick:()=>u(z(n,e,o)).then(()=>N("✅ 已复制 Fluent-M3U8"))}];return r&&a.push({label:"🔑 复制 x-cdn-auth 头",onClick:()=>u(`${r.key}: ${r.value}`).then(()=>N("✅ 已复制 x-cdn-auth"))}),a.push({label:"📋 复制 yt-dlp 命令（备用）",onClick:()=>u(function(e,n,o){const r=t.SAVE_DIR?t.SAVE_DIR.replace(/\\/g,"/"):"",a=[`yt-dlp "${l(e)}"`];a.push(`-o "${l((n||"video")+".%(ext)s")}"`),r&&a.push(`-P "${l(r)}"`);t.EMBED_REFERER&&a.push(`--referer "${l(o||location.href)}"`);t.EMBED_USER_AGENT&&a.push(`--user-agent "${l(t.USER_AGENT)}"`);if(t.EMBED_COOKIE){const e=document.cookie||"";e&&a.push(`--add-header "Cookie: ${l(e)}"`)}t.EMBED_ORIGIN&&a.push(`--add-header "Origin: ${l(location.origin)}"`);const i=g();i&&t.EMBED_CDN_AUTH&&a.push(`--add-header "${i.key}: ${l(i.value)}"`);return a.join(" ")}
(e,n,o)).then(()=>N("✅ 已复制 yt-dlp 命令"))},{label:"🌐 在新标签页打开",onClick:()=>{window.open(e,"_blank")}}),a}
function U(){let e=document.getElementById("duanju-panel");if(e)return e;var n;e=document.createElement("div"),e.id="duanju-panel",e.style.cssText="position:fixed;top:12px;right:12px;z-index:2147483646;width:780px;max-width:94vw;max-height:90vh;overflow:auto;background:#18181b;color:#e4e4e7;font:12px/1.55 ui-monospace,Menlo,monospace;padding:14px;border-radius:10px;box-shadow:0 12px 48px rgba(0,0,0,0.75);border:1px solid #3f3f46;",e.innerHTML=`\n                <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">\n                    <b style="color:#fff;font-size:13px;">⚡ 黄果短剧 · Fluent-M3U8 三字段 v20.5</b>\n                    <button id="duanju-close" style="padding:3px 10px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:4px;">✕</button>\n                </div>\n                <div style="margin-bottom:10px;display:flex;align-items:center;flex-wrap:wrap;gap:8px;">\n                    <button id="duanju-start" style="padding:8px 18px;cursor:pointer;background:#2563eb;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🚀 并发深度爬取</button>\n                    <button id="duanju-current" style="padding:8px 18px;cursor:pointer;background:#7c3aed;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🎬 抓取当前页</button>\n                    <button id="duanju-stop" style="padding:8px 12px;cursor:pointer;background:#dc2626;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;display:none;">⏹ 停止</button>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-referer" type="checkbox" ${t.EMBED_REFERER?"checked":""}> Referer</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-ua" type="checkbox" ${t.EMBED_USER_AGENT?"checked":""}> UA</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cookie" type="checkbox" ${t.EMBED_COOKIE?"checked":""}> Cookie</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-origin" type="checkbox" ${t.EMBED_ORIGIN?"checked":""}> Origin</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cdnauth" type="checkbox" ${t.EMBED_CDN_AUTH?"checked":""}> x-cdn-auth</label>\n                    <span id="duanju-start-hint" style="color:#71717a;font-size:11px;flex-basis:100%;">就绪 · 并发=${t.IFRAME_CONCURRENCY} · 单集超时=${t.IFRAME_TIMEOUT_MS/1e3}s</span>\n                </div>\n                <div style="margin-bottom:10px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;flex:1;min-width:280px;">保存目录:\n                        <input id="duanju-savedir" type="text" value="${t.SAVE_DIR}" style="flex:1;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:4px 8px;font:inherit;">\n                    </label>\n                    <span style="color:#71717a;font-size:11px;">字段: <b style="color:#22d3ee;">name|url|完整请求</b></span>\n                </div>\n                <div id="duanju-auth-info" style="margin-bottom:10px;padding:6px 10px;background:#14532d;border:1px solid #166534;border-radius:5px;color:#4ade80;font-size:11px;line-height:1.5;"></div>\n                <div style="display:flex;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">\n                    <button id="duanju-copy-m3u8" style="padding:6px 16px;cursor:pointer;background:#0891b2;color:#fff;border:none;border-radius:5px;font-weight:bold;font-size:12px;">📋 复制 Fluent-M3U8</button>\n                    <button id="duanju-copy-auth" style="padding:6px 14px;cursor:pointer;background:#ca8a04;color:#fff;border:none;border-radius:5px;font-weight:bold;font-size:12px;">🔑 复制 x-cdn-auth</button>\n                    <button id="duanju-preview" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">预览</button>\n                    <button id="duanju-log-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📜 日志</button>\n                    <button id="duanju-debug-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#a1a1aa;border:none;border-radius:5px;">🐛 Debug: OFF</button>\n                    <button id="duanju-status-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📊 状态</button>\n                </div>\n                <div id="duanju-aux-bar" style="display:none;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">\n                    <button id="duanju-log-copy" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📋 复制日志</button>\n                    <button id="duanju-log-download" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">💾 下载</button>\n                    <button id="duanju-log-clear" style="padding:5px 12px;cursor:pointer;background:#7f1d1d;color:#e4e4e7;border:none;border-radius:5px;">🗑 清空日志</button>\n                    <label style="color:#a1a1aa;font-size:11px;cursor:pointer;"><input id="duanju-autoscroll" type="checkbox" checked> 自动滚动</label>\n                    <span id="duanju-log-count" style="color:#71717a;font-size:11px;align-self:center;"></span>\n                </div>\n                <div id="duanju-status" style="color:#a1a1aa;margin-bottom:6px;">就绪</div>\n                <div id="duanju-progress" style="display:none;margin-bottom:10px;">\n                    <div style="height:6px;background:#27272a;border-radius:3px;overflow:hidden;">\n                        <div id="duanju-progress-bar" style="height:100%;width:0%;background:linear-gradient(90deg,#2563eb,#16a34a);transition:width 0.15s;"></div>\n                    </div>\n                </div>\n                <div id="duanju-summary" style="margin-bottom:10px;color:#a1a1aa;"></div>\n                <div id="duanju-list"></div>\n                <pre id="duanju-preview-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:300px;overflow:auto;color:#4ade80;font-size:11px;white-space:pre-wrap;word-break:break-all;"></pre>\n                <pre id="duanju-log-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:360px;overflow:auto;font-size:11px;white-space:pre-wrap;word-break:break-all;line-height:1.5;"></pre>\n                <pre id="duanju-status-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:280px;overflow:auto;color:#67e8f9;font-size:11px;white-space:pre-wrap;word-break:break-all;line-height:1.5;"></pre>\n            `,document.body.appendChild(e),(n=e.querySelector("#duanju-list"))&&!n.__duanjuCtxBound&&(n.__duanjuCtxBound=!0,n.addEventListener("contextmenu",e=>{const t=e.target.closest(".duanju-video-row");if(!t)return;e.preventDefault(),e.stopPropagation();const n=t.dataset.videoUrl||"",o=t.dataset.videoName||"video",r=t.dataset.videoReferer||location.href;n&&O(e.clientX,e.clientY,D(n,o,r))})),B(),C(),e.querySelector("#duanju-close").onclick=()=>e.remove(),e.querySelector("#duanju-start").onclick=()=>K(),e.querySelector("#duanju-stop").onclick=()=>{r.shouldStop=!0,y.warn("用户请求停止"),N("⏹ 已请求停止")},e.querySelector("#duanju-current").onclick=()=>{setTimeout(()=>{try{Y()}catch(e){N("❌ "+e.message)}},0)},e.querySelector("#duanju-referer").onchange=e=>{t.EMBED_REFERER=e.target.checked},e.querySelector("#duanju-ua").onchange=e=>{t.EMBED_USER_AGENT=e.target.checked},e.querySelector("#duanju-cookie").onchange=e=>{t.EMBED_COOKIE=e.target.checked},e.querySelector("#duanju-origin").onchange=e=>{t.EMBED_ORIGIN=e.target.checked},e.querySelector("#duanju-cdnauth").onchange=e=>{t.EMBED_CDN_AUTH=e.target.checked,C()},e.querySelector("#duanju-savedir").oninput=e=>{t.SAVE_DIR=e.target.value.trim()},e.querySelector("#duanju-copy-m3u8").onclick=()=>{const e=j();if(!e.length)return void alert("还没有爬取结果");const t=G(e);t.length?u(X(t)).then(()=>N("✅ 已复制 Fluent-M3U8（3 字段）")):alert("没有可导出的 m3u8 地址")},e.querySelector("#duanju-copy-auth").onclick=()=>{const e=g();e?u(`${e.key}: ${e.value}`).then(()=>{N(`✅ 已复制: ${e.key}: ${e.value}`),y.ok(`x-cdn-auth = ${e.key}: ${e.value}`)}):alert("页面中没有 cdnAuthKey/cdnAuthValue")},e.querySelector("#duanju-preview").onclick=()=>{const n=e.querySelector("#duanju-preview-box");if("block"===n.style.display)return void(n.style.display="none");const o=j(),r=P(o,t.M3U8_OUTPUT_SUFFIX),a=X(G(o)),i=g(),l=i?`[第 3 字段] ${i.key} = ${i.value}\n`:"";n.textContent=`[保存目录] ${t.SAVE_DIR}\n[格式] Fluent-M3U8 3 字段：name|url|完整请求\n${l}━━━ ${r} ━━━\n\n`+(a||"(空)"),n.style.display="block"};const o=e.querySelector("#duanju-aux-bar"),a=e.querySelector("#duanju-log-box"),i=e.querySelector("#duanju-status-box"),l=e.querySelector("#duanju-log-toggle"),s=e.querySelector("#duanju-debug-toggle"),c=e.querySelector("#duanju-status-toggle");function d(){o.style.display="block"===a.style.display||"block"===i.style.display?"flex":"none"}l.onclick=()=>{const e="block"!==a.style.display;a.style.display=e?"block":"none",l.style.background=e?"#1e3a8a":"#3f3f46",d(),e&&(E(),x())},s.onclick=()=>{const e=!y.debugEnabled;y.setDebug(e),s.textContent="🐛 Debug: "+(e?"ON":"OFF"),s.style.color=e?"#4ade80":"#a1a1aa",s.style.background=e?"#14532d":"#3f3f46"},c.onclick=()=>{const e="block"!==i.style.display;i.style.display=e?"block":"none",c.style.background=e?"#1e3a8a":"#3f3f46",d(),e&&(S(),$||($=setInterval(S,500)))},e.querySelector("#duanju-log-copy").onclick=()=>{const e=y.toText();e?u(e).then(()=>N("✅ 日志已复制")):alert("暂无日志")},e.querySelector("#duanju-log-download").onclick=()=>{const e=y.toText();if(!e)return void alert("暂无日志");const t=new Blob([e],{type:"text/plain;charset=utf-8"}),n=URL.createObjectURL(t),o=new Date,r=e=>String(e).padStart(2,"0"),a=`huangguo_log_${o.getFullYear()}${r(o.getMonth()+1)}${r(o.getDate())}_${r(o.getHours())}${r(o.getMinutes())}${r(o.getSeconds())}.txt`,i=document.createElement("a");i.href=n,i.download=a,document.body.appendChild(i),i.click(),setTimeout(()=>{URL.revokeObjectURL(n),i.remove()},1e3)},e.querySelector("#duanju-log-clear").onclick=()=>{confirm("确定清空所有日志？")&&(y.clear(),y.info("日志已清空"))};const p=e.querySelector("#duanju-autoscroll");return p.checked=y.autoScroll,p.onchange=e=>y.setAutoScroll(e.target.checked),e}function C(){const e=document.getElementById("duanju-auth-info");if(!e)return;const n=g();if(n){const o=t.EMBED_CDN_AUTH?n.value:"(未启用)";e.style.background=t.EMBED_CDN_AUTH?"#14532d":"#422006",e.style.borderColor=t.EMBED_CDN_AUTH?"#166534":"#854d0e",e.style.color=t.EMBED_CDN_AUTH?"#4ade80":"#fbbf24",e.innerHTML=`✅ 3 字段模式已启用 · 第 3 字段 <b>${i(n.key)}</b> = <code>${i(o)}</code>`}else e.style.background="#422006",e.style.borderColor="#854d0e",e.style.color="#fbbf24",e.innerHTML="⚠️ 页面未发现 cdnAuthKey/cdnAuthValue，第 3 字段将为空"}function N(e){const t=document.getElementById("duanju-status");t&&(t.textContent=e)}function L(e,t){const n=document.getElementById("duanju-progress"),o=document.getElementById("duanju-progress-bar");n&&o&&(n.style.display="block",o.style.width=(t>0?Math.round(100*e/t):0)+"%")}function B(){const e=document.getElementById("duanju-progress");e&&(e.style.display="none")}function F(e){const n=document.getElementById("duanju-start"),o=document.getElementById("duanju-current"),r=document.getElementById("duanju-stop"),a=document.getElementById("duanju-start-hint");n&&(e?(n.disabled=!0,n.textContent="⏳ 爬取中...",n.style.background="#525252",o&&(o.disabled=!0,o.style.opacity="0.5"),r&&(r.style.display="inline-block"),a&&(a.textContent="正在并发加载 iframe 并 Hook m3u8…")):(n.disabled=!1,n.textContent="🚀 并发深度爬取",n.style.background="#2563eb",o&&(o.disabled=!1,o.style.opacity="1"),r&&(r.style.display="none"),a&&(a.textContent=`就绪 · 并发=${t.IFRAME_CONCURRENCY} · 单集超时=${t.IFRAME_TIMEOUT_MS/1e3}s`),B()))}
function P(e,n=""){const o=function(e){if(!e)return"untitled";let t=String(e).replace(/[<>:"/\\|?*\x00-\x1F]/g,"_").replace(/\s+/g," ").replace(/^[\s.]+|[\s.]+$/g,"").trim();return/^(CON|PRN|AUX|NUL|COM\d|LPT\d)$/i.test(t)&&(t="_"+t),t.length>80&&(t=t.slice(0,80).trim()),t||"untitled"}(function(e){const t=e.map(e=>(e.baseTitle||"").trim()).filter(Boolean);if(!t.length)return"黄果短剧";let n=t[0];for(let e=1;e<t.length;e++){let o=0;for(;o<n.length&&o<t[e].length&&n[o]===t[e][o];)o++;if(n=n.slice(0,o).trim(),!n)break}return n=n.replace(/[\s\-_·,，。.、:：]+$/,""),n&&n.length>=2?n:t[0]}(e));return o+(n||"")+t.OUTPUT_EXT}function q(e){const t=e.baseTitle||"",n=`第${s(e.seq)}集`,o=e.original||n;return t?`${t} ${o}`:o}function G(e){const t=[];for(const n of e){const e=(n.videos||[]).filter(c);if(!e.length)continue;const o=n.url||location.href,{start:r=0,end:a=0}=n.epInfo||{},i=r>0&&a>=r,l=i&&r===a,u=n.baseTitle||"";for(let n=0;n<e.length;n++){let a=0,c="";l&&e.length>1?(a=r,c=f(e[n],n),c&&(c="_"+c)):i&&(a=r+n);const d=a>0?`第${s(a)}集${c}`:"",p={url:e[n],seq:a>0?a:n+1,original:d,baseTitle:u,referer:o,name:""};p.name=q(p),t.push(p)}}return t}
function H(e,n){const o=[];let r=null;try{r=new URL(e||location.href,location.href)}catch(e){}o.push("GET "+(r?r.href:e||"")+" HTTP/1.1"),r&&o.push("Host: "+r.host),o.push("Referer: "+(n||location.href));try{o.push("User-Agent: "+(t.USER_AGENT||navigator.userAgent||""))}catch(e){}try{const e=document.cookie||"";e&&o.push("Cookie: "+e)}catch(e){}try{o.push("Origin: "+location.origin)}catch(e){}
try{if("function"==typeof getFingerprintHeaders){const t=getFingerprintHeaders(e);for(const e in t)null!=t[e]&&""!==t[e]&&o.push(e+": "+t[e])}}catch(e){}
try{{const e=g();e&&e.key&&e.value&&o.push(e.key+": "+e.value)}}catch(e){}return o.join("; ")}function z(e,n,o){const r={name:d(e||"video"),url:d(n),referer:t.EMBED_REFERER?d(o||location.href):"",ua:t.EMBED_USER_AGENT?d(t.USER_AGENT):"",cookie:t.EMBED_COOKIE?p():"","full-request":H(n,o)};return t.M3U8_FIELDS.map(e=>null!=r[e]?String(r[e]):"").join(t.M3U8_FIELD_SEP)}function X(e){return e.map(e=>z(e.name,e.url,e.referer)).join("\n")}function V(e){const n=document.getElementById("duanju-list"),o=document.getElementById("duanju-summary");if(!n)return;const r=G(e),a=new Map;r.forEach(e=>a.set(e.url,e));const l=e.length?P(e,t.M3U8_OUTPUT_SUFFIX):"—";let s="";e.forEach((e,t)=>{s+='<div style="margin-bottom:12px;padding-bottom:10px;border-bottom:1px solid #27272a;">';const n=(e.videos||[]).filter(c),o=n.map(e=>a.get(e)?.name||"").filter(Boolean)[0]||e.title,r=n.length?"✅":e._error?"❌":"⏳";s+=`<div style="color:#fbbf24;font-weight:bold;">${r} [${t+1}] ${i(o)}</div>`,n.length?n.forEach(t=>{const n=a.get(t),o=n?n.name+".ts":"video.ts",r=n&&n.referer||e.url||location.href;s+=`<div class="duanju-video-row" data-video-url="${i(t)}" data-video-name="${i(n?n.name:"video")}" data-video-referer="${i(r)}" style="margin-left:6px;word-break:break-all;cursor:context-menu;padding:2px 4px;">\n                            <span style="color:#22d3ee;font-weight:bold;">${i(o)}</span>\n                            <div style="color:#4ade80;margin-left:6px;">${i(t)}</div>\n                        </div>`}):s+=`<div style="color:#f87171;margin-left:6px;font-size:11px;">❌ ${i(e._error||"未捕获 m3u8")}</div>`,s+="</div>"}),n.innerHTML=s;const u=e.reduce((e,t)=>e+(t.videos||[]).filter(c).length,0),d=e.filter(e=>(e.videos||[]).some(c)).length,p=e.filter(e=>!(e.videos||[]).some(c)).length,g=G(e);o.innerHTML=`\n                <span style="color:#4ade80;">✓ ${d}</span> /\n                <span style="color:#f87171;">✗ ${p}</span> · 共 ${e.length} 集 ·\n                <span style="color:#22d3ee;">${u}</span> 条<br>\n                <span style="color:#e4e4e7;">📄 文件名: </span><span style="color:#22d3ee;">${i(l)}</span>\n                <span style="color:#71717a;">(${g.length} 行 · 3 字段)</span>\n            `,I(e,!1),x()}
async function W(e,n){if(r.shouldStop)return;if(_.has(e)&&_.get(e).length>0)return void y.info(`第${s(e)}集 ✅ 已捕获，跳过`);const o=n.replace(/\/$/,""),i=[];1===e&&i.push(n),i.push(n+"ep-"+e+"/"),e>1&&(i.push(o+"/?ep="+e),i.push(o+"/?__view=mobile&ep="+e),i.push(o+"/?from="+e));
const l=[];i.forEach(e=>{l.indexOf(e)<0&&l.push(e)});for(let n=0;n<l.length;n++){if(r.shouldStop)return;if(_.has(e)&&_.get(e).length>0)return void(n>0&&y.ok(`第${s(e)}集 ✅ 通过 URL 变体捕获`));const o=l[n];y.info(`📺 第${s(e)}集 加载中… (尝试 ${n+1}/${l.length}) ${o}`);const i=document.createElement("iframe");i.style.cssText="position:fixed;left:0;top:0;width:2px;height:2px;opacity:0.01;pointer-events:none;border:0;z-index:-1;",i.setAttribute("allow","autoplay; encrypted-media");let c=null,h=null,dTimer=null;const u=new Promise(t=>{h=t;c=n=>{n.detail&&n.detail.ep===e&&t("captured")},window.addEventListener("huangguo:m3u8",c),_.has(e)&&_.get(e).length>0&&t("captured")});const d=()=>{if(r.shouldStop)return;if(!(_.has(e)&&_.get(e).length>0)){let n=[];try{n=(i.contentWindow&&i.contentWindow.performance?i.contentWindow.performance.getEntriesByType("resource"):[]).map(e=>e&&e.name).filter(e=>typeof e==="string"&&/m3u8/i.test(e))}catch(e){}n.length&&n.forEach(n=>w({url:n,ep:e,source:"performance"}))}if(_.has(e)&&_.get(e).length>0){h&&h("captured");return}dTimer=setTimeout(d,250)};i.src=o,document.body.appendChild(i);dTimer=setTimeout(d,200);try{"timeout"===await Promise.race([u,a(t.IFRAME_TIMEOUT_MS).then(()=>"timeout")])&&(await a(t.IFRAME_GRACE_MS),d());if(_.has(e)&&_.get(e).length>0){y.ok(`第${s(e)}集 ✅ 捕获`),c&&window.removeEventListener("huangguo:m3u8",c);dTimer&&clearTimeout(dTimer);try{i.remove()}catch(e){}return}}finally{c&&window.removeEventListener("huangguo:m3u8",c);dTimer&&clearTimeout(dTimer);try{i.remove()}catch(e){}}}y.warn(`第${s(e)}集 ⚠️ 所有 URL 变体均未捕获（手动播放后重试）`)}
async function K(){if(n)return;U(),C();const e=T();if(!e)return y.error("无法从页面解析剧集信息（#videoInitialData 与 ld+json 均失败）"),void N("❌ 无法获取剧集信息");y.info("══════════════════════════════════════"),y.info(`🚀 并发深度爬取 | ${e.name} | 总集数=${e.total}`),y.info(`并发=${t.IFRAME_CONCURRENCY} · 单集超时=${t.IFRAME_TIMEOUT_MS/1e3}s`),y.info("输出：Fluent-M3U8 3 字段（name|url|完整请求）");const o=g();o&&y.info(`x-cdn-auth = ${o.key}: ${o.value}`),n=!0,r.shouldStop=!1,F(!0),L(0,e.total),window.__huangguo_captured&&window.__huangguo_captured.forEach(w);const a=location.origin+"/video/"+e.id+"/",i=performance.now();let l=0;for(let t=1;t<=e.total;t++)_.has(t)&&_.get(t).length>0&&l++;l>0&&y.info(`已有 ${l} 集已捕获，自动跳过`);let u=l;L(u,e.total);const d=[];for(let t=1;t<=e.total;t++)_.has(t)&&_.get(t).length>0||d.push(async()=>{r.shouldStop||(await W(t,a),u++,L(u,e.total),N(`⚡ ${u}/${e.total} · 第${s(t)}集完成`))});await async function(e,t){const n=new Set;for(const o of e){if(r.shouldStop)break;const e=Promise.resolve().then(()=>o());let a;a=e.finally(()=>n.delete(a)),n.add(a),n.size>=t&&await Promise.race(n)}await Promise.allSettled(Array.from(n))}(d,t.IFRAME_CONCURRENCY);const p=[];for(let t=1;t<=e.total;t++){const e=(_.get(t)||[]).filter(c),n=[];e.forEach(e=>{n.indexOf(e)<0&&n.push(e)}),p.push({ep:t,url:n[0]||null,urls:n,error:n.length?null:"未捕获"})}const f=A(p,e);V(f),I(f,!0);const h=p.filter(e=>e.url).length,m=p.length-h,b=((performance.now()-i)/1e3).toFixed(1);y.info("──────────────────────────────────────"),y.info(`📊 汇总: 成功 ${h} / 失败 ${m} / 总计 ${p.length} · 用时 ${b}s`),y.info("══════════════════════════════════════"),N(`✅ 完成 · ${h}/${p.length} 集 · 用时 ${b}s`),n=!1,F(!1),r.shouldStop=!1}function Y(){if(o)return;o=!0,setTimeout(()=>{o=!1},500),U();const e=T();if(!e)return void alert("无法获取剧集信息");const t=e.currentEp,n=(_.get(t)||[]).filter(c);if(!n.length)return y.warn(`当前页 第${t}集 尚未捕获 m3u8，请先播放视频`),void N("⚠️ 请先播放视频，Hook 会自动捕获");const r=A([{ep:t,url:n[0],urls:n,error:null}],e);V(r),I(r,!0),y.ok(`抓取当前页 · 第${t}集 · ${n.length} 个 m3u8`),N(`✅ 当前页第${t}集已提取`)}
function J(){if(!document.body)return void setTimeout(J,100);y.load(),U();const e=document.getElementById("duanju-debug-toggle");e&&(e.textContent="🐛 Debug: "+(y.debugEnabled?"ON":"OFF"),e.style.color=y.debugEnabled?"#4ade80":"#a1a1aa",e.style.background=y.debugEnabled?"#14532d":"#3f3f46");const n=document.getElementById("duanju-autoscroll");n&&(n.checked=y.autoScroll),y.info(`面板已就绪 | ${location.host}${location.pathname}`),N("就绪，等待页面加载...");let o=0;const r=setInterval(()=>{o++;const e=T();if(e){clearInterval(r),C(),y.info(`SPA 就绪 | ${e.name} | ${e.total} 集`),N(`就绪 · ${e.name} · 共 ${e.total} 集`);const n=document.getElementById("duanju-start-hint");n&&(n.textContent=`就绪 · 并发=${t.IFRAME_CONCURRENCY} · 单集超时=${t.IFRAME_TIMEOUT_MS/1e3}s`)}else o>60&&(clearInterval(r),y.warn("页面 meta 加载超时"),N("⚠️ 页面 meta 加载超时"))},100)}GM_registerMenuCommand("🎬 抓取当前页视频",()=>{U();try{Y()}catch(e){alert("失败: "+e.message)}}),GM_registerMenuCommand("🚀 并发深度爬取",()=>{U(),K()}),GM_registerMenuCommand("🔑 复制 x-cdn-auth",()=>{const e=g();e?u(`${e.key}: ${e.value}`).then(()=>alert(`已复制: ${e.key}: ${e.value}`)):alert("页面中没有 cdnAuthKey/cdnAuthValue")}),GM_registerMenuCommand("🐛 切换 Debug 模式",()=>{U(),y.setDebug(!y.debugEnabled);const e=document.getElementById("duanju-debug-toggle");e&&(e.textContent="🐛 Debug: "+(y.debugEnabled?"ON":"OFF"),e.style.color=y.debugEnabled?"#4ade80":"#a1a1aa",e.style.background=y.debugEnabled?"#14532d":"#3f3f46")}),GM_registerMenuCommand("📜 导出日志到剪贴板",()=>{U();const e=y.toText();e?u(e).then(()=>alert("日志已复制（"+y.count()+" 条）")):alert("暂无日志")}),"loading"===document.readyState?document.addEventListener("DOMContentLoaded",J):J()}(),
0===t.indexOf("/drama/")&&(/^liz\d+\.com$/.test(e)||/^lizdj\d+\.com$/.test(e))&&function(){const e="v20.6",t=new Map,n=new Set,o=function(){try{return window.top!==window.self}catch(e){return!0}}();
function r(){
let e=location.pathname.match(/\/dramas?\/([^\/]+)\/ep-(\d+)/i);return e?{id:e[1],ep:parseInt(e[2],10)}:(
e=location.pathname.match(/ep-(\d+)/i),e?{id:"",ep:parseInt(e[1],10)}:null)}function a(e){if(!e||"string"!=typeof e)return;if(!/\.m3u8(?:[?#]|$)/i.test(e))return;
let a;try{a=new URL(e,location.href).href}catch(t){a=e}if(n.has(a))return;const i=r();
let l=i?i.ep:0;if(!i){const e=a.match(/(?:ep(?:isode)?[-/=](\d+))/i);e&&(l=parseInt(e[1],10))}if(n.add(a),t.has(l)||t.set(l,[]),t.get(l).push(a),console.log(`[荔枝] 捕获 m3u8 · 第${l}集:`,a),o)try{window.parent.postMessage({type:"liz-m3u8",ep:l,url:a},"*")}catch(e){}else try{window.dispatchEvent(new CustomEvent("liz-m3u8",{detail:{ep:l,url:a}}))}catch(e){}}
function i(){try{
const e=document.querySelectorAll('script[type="application/ld+json"]');for(const t of e){const e=(t.textContent||"").trim();if(!e)continue;let n;try{n=JSON.parse(e)}catch(e){continue}const o=Array.isArray(n)?n:[n];for(const e of o){if(!e||"object"!=typeof e)continue;const t=e.contentUrl||e.associatedMedia&&e.associatedMedia.contentUrl;t&&/\.m3u8(?:[?#]|$)/i.test(t)&&a(t)}}
const t=document.querySelectorAll("video source[src], video[src]");for(const e of t){const t=e.getAttribute("src")||"";/^https?:\/\//i.test(t)&&/\.m3u8(?:[?#]|$)/i.test(t)&&a(t)}}catch(e){}}function l(){try{const e=performance.getEntriesByType("resource");for(const t of e)t&&t.name&&/\.m3u8(?:\?|#|$)/i.test(t.name)&&a(t.name)}catch(e){}}try{new PerformanceObserver(e=>{for(const t of e.getEntries())t.name&&/\.m3u8(?:\?|#|$)/i.test(t.name)&&a(t.name)}).observe({entryTypes:["resource"]})}catch(e){}try{const e=XMLHttpRequest.prototype.open;XMLHttpRequest.prototype.open=function(t,n){try{n&&a(n)}catch(e){}return e.apply(this,arguments)}}catch(e){}try{const e=window.fetch;window.fetch=function(t){try{const e="string"==typeof t?t:t&&t.url;e&&a(e)}catch(e){}return e.apply(this,arguments)}}catch(e){}try{const e=MediaSource.prototype.addSourceBuffer;MediaSource.prototype.addSourceBuffer=function(t){const n=e.apply(this,arguments);try{setTimeout(i,300),setTimeout(l,500),setTimeout(l,1500);const e=n.appendBuffer;n.appendBuffer=function(t){return n.__lizMseTouched||(n.__lizMseTouched=!0,setTimeout(l,300)),e.apply(this,arguments)}}catch(e){}return n}}catch(e){}if(o)return void window.addEventListener("load",()=>{setTimeout(()=>{try{const e=document.querySelector('.player__play, .vp-center button[aria-label="播放"]');e&&e.click()}catch(e){}},300),setTimeout(i,400),setTimeout(l,1e3),setTimeout(l,2500)});
const s={CONCURRENCY:3,IFRAME_TIMEOUT_MS:15e3,IFRAME_SETTLE_MS:800,PERFORMANCE_POLL_MS:600,M3U8_FIELDS:["name","url","full-request"],M3U8_FIELD_SEP:"#",M3U8_TXT_FORMAT:"fluent",OUTPUT_EXT:".txt",M3U8_OUTPUT_SUFFIX:"_m3u8",PAD_WIDTH:2,SAVE_DIR:"E:/Downloads",EMBED_REFERER:!0,EMBED_USER_AGENT:!0,USER_AGENT:navigator.userAgent||"Mozilla/5.0",EMBED_COOKIE:!0,EMBED_ORIGIN:!0,EMBED_CDN_AUTH:!1,EMBED_FINGERPRINT:!1,// 默认关闭，输出格式与其他站点一致（3 字段）
LOG_MAX_MEM:2e3,LOG_MAX_PERSIST:500},c=["sec-ch-ua","sec-ch-ua-mobile","sec-ch-ua-platform","sec-fetch-dest","sec-fetch-mode","sec-fetch-site","Accept-Language","Accept-Encoding"];
let u=null;
function d(e){const t=function(){if(u)return u;const e={};
try{const t=navigator.userAgentData;t&&Array.isArray(t.brands)&&t.brands.length&&(e["sec-ch-ua"]=t.brands.map(e=>`"${e.brand}";v="${e.version}"`).join(", "),e["sec-ch-ua-mobile"]=t.mobile?"?1":"?0",t.platform&&(e["sec-ch-ua-platform"]=`"${t.platform}"`))}catch(e){}if(!e["sec-ch-ua"]){const t=navigator.userAgent.match(/Chrome\/(\d+)/),n=t?t[1]:"124";e["sec-ch-ua"]=`"Not_A Brand";v="8", "Chromium";v="${n}", "Google Chrome";v="${n}"`}if(e["sec-ch-ua-mobile"]||(e["sec-ch-ua-mobile"]=/Mobile|Android/i.test(navigator.userAgent)?"?1":"?0"),!e["sec-ch-ua-platform"]){const t=navigator.userAgent;let n="Windows";/Macintosh|Mac OS X/i.test(t)?n="macOS":/Android/i.test(t)?n="Android":/Linux/i.test(t)&&!/Android/i.test(t)?n="Linux":/CrOS/i.test(t)?n="Chrome OS":/iPhone|iPad|iPod/i.test(t)&&(n="iOS"),e["sec-ch-ua-platform"]=`"${n}"`}e["sec-fetch-dest"]="empty",e["sec-fetch-mode"]="cors";
const t=navigator.language||"zh-CN",n=t.split("-")[0];return e["Accept-Language"]=`${t},${n};q=0.9,en;q=0.8`,
e["Accept-Encoding"]="gzip, deflate, br, zstd",u=e,e}(),n={};for(const e of c)"sec-fetch-site"!==e&&null!=t[e]&&(n[e]=t[e]);let o="cross-site";if(e)try{const t=new URL(e,location.href);t.host===location.host?o="same-origin":t.hostname!==location.hostname&&t.hostname.split(".").slice(-2).join(".")===location.hostname.split(".").slice(-2).join(".")&&(o="same-site")}catch(e){}n["sec-fetch-site"]=o;
const r={};for(const e of c)null!=n[e]&&(r[e]=n[e]);return r}
let p=!1,g=!1;const f={shouldStop:!1},h=e=>new Promise(t=>setTimeout(t,e));function y(e){return String(null==e?"":e).replace(/[&<>"']/g,e=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[e]))}function m(e){return String(null==e?"":e).replace(/"/g,'\\"')}function b(e){return String(e).padStart(s.PAD_WIDTH,"0")}function E(e){return/\.m3u8(?:\?|#|$)/i.test(e||"")}function x(e,t){if(!e)return"";const n=e.match(/(\d{3,4})[pP](?:\.m3u8|\?|\/|$)/);if(n)return n[1]+"p";const o=e.match(/[_\-/](1080|720|540|480|360)(?:[_\-/.]|$)/);return o?o[1]+"p":t>0?"v"+(t+1):""}function _(e){return navigator.clipboard?.writeText?navigator.clipboard.writeText(e):new Promise((t,n)=>{const o=document.createElement("textarea");o.value=e,o.style.cssText="position:fixed;top:-1000px;left:-1000px;opacity:0;",document.body.appendChild(o),o.select();try{document.execCommand("copy"),t()}catch(e){n(e)}document.body.removeChild(o)})}function v(){try{return document.cookie||""}catch{return""}}function w(){return location.origin}
function $(e,t){const n=[];let o=null;try{o=new URL(e||location.href,location.href)}catch(e){}n.push("GET "+(o?o.href:e||"")+" HTTP/1.1"),o&&n.push("Host: "+o.host),n.push("Referer: "+(t||location.href));try{n.push("User-Agent: "+(s.USER_AGENT||navigator.userAgent||""))}catch(e){}try{const e=document.cookie||"";e&&n.push("Cookie: "+e)}catch(e){}try{n.push("Origin: "+location.origin)}catch(e){}
try{{const t=d(e);for(const e in t)null!=t[e]&&""!==t[e]&&n.push(e+": "+t[e])}}catch(e){}
try{if("function"==typeof getCdnAuth){const e=getCdnAuth();e&&e.key&&e.value&&n.push(e.key+": "+e.value)}}catch(e){}return n.join("; ")}function S(e,t,n){const o={name:e||"video",url:t,referer:s.EMBED_REFERER?n||location.href:"",ua:s.EMBED_USER_AGENT?s.USER_AGENT:"",cookie:s.EMBED_COOKIE?v():"","full-request":$(t,n)};return[...s.M3U8_FIELDS].map(e=>null!=o[e]?String(o[e]):"").join(s.M3U8_FIELD_SEP||"#")}
const M={INFO:"#93c5fd",OK:"#4ade80",WARN:"#fbbf24",ERROR:"#f87171",DEBUG:"#a1a1aa"},T={entries:[],debugEnabled:!1,autoScroll:!0,_saveTimer:null,_fmt(e){const t=new Date(e),n=e=>String(e).padStart(2,"0");return`${t.getFullYear()}-${n(t.getMonth()+1)}-${n(t.getDate())} ${n(t.getHours())}:${n(t.getMinutes())}:${n(t.getSeconds())}`},add(e,t){if("DEBUG"===e&&!this.debugEnabled)return;const n={ts:Date.now(),level:e,msg:String(t)};this.entries.push(n),this.entries.length>s.LOG_MAX_MEM&&this.entries.splice(0,this.entries.length-s.LOG_MAX_MEM),console.log(`[荔枝] [${String(e).padEnd(5)}] ${t}`),R(),this._scheduleSave()},info(e){this.add("INFO",e)},ok(e){this.add("OK",e)},warn(e){this.add("WARN",e)},error(e){this.add("ERROR",e)},debug(e){this.add("DEBUG",e)},setDebug(e){this.debugEnabled=!!e;try{GM_setValue("liz_debug",!!e)}catch(e){}this.add("INFO","Debug 模式已 "+(e?"开启":"关闭")),R()},setAutoScroll(e){this.autoScroll=!!e;try{GM_setValue("liz_autoscroll",!!e)}catch(e){}},_scheduleSave(){this._saveTimer||(this._saveTimer=setTimeout(()=>{this._saveTimer=null,this.save()},1500))},save(){try{GM_setValue("liz_logs",JSON.stringify(this.entries.slice(-s.LOG_MAX_PERSIST)))}catch(e){}},load(){try{const e=JSON.parse(GM_getValue("liz_logs","[]"));Array.isArray(e)&&(this.entries=e.filter(e=>e&&e.ts&&"string"==typeof e.msg))}catch(e){this.entries=[]}try{this.debugEnabled=!!GM_getValue("liz_debug",!1)}catch(e){}try{this.autoScroll=!1!==GM_getValue("liz_autoscroll",!0)}catch(e){}},clear(){this.entries=[];try{GM_setValue("liz_logs","[]")}catch(e){}R()},toText(){return this.entries.map(e=>`[${this._fmt(e.ts)}] [${String(e.level||"INFO").padEnd(5)}] ${e.msg}`).join("\n")},count(){return this.entries.length},stats(){const e={INFO:0,OK:0,WARN:0,ERROR:0,DEBUG:0};for(const t of this.entries)null!=e[t.level]&&e[t.level]++;return e}};let k=!1;function R(){k||(k=!0,requestAnimationFrame(()=>{k=!1,j(),I()}))}function j(){const e=document.getElementById("duanju-log-box");e&&"none"!==e.style.display&&(T.entries.length?(e.innerHTML=T.entries.map(e=>{const t=M[e.level]||"#e4e4e7";return`<span style="color:#525252;">[${T._fmt(e.ts)}]</span> <span style="color:${t};">[${String(e.level||"INFO").padEnd(5)}]</span> <span style="color:#e4e4e7;">${y(e.msg)}</span>`}).join("\n"),T.autoScroll&&(e.scrollTop=e.scrollHeight)):e.innerHTML='<span style="color:#71717a;">(暂无日志)</span>')}function I(){const e=document.getElementById("duanju-log-count");if(!e)return;const t=T.stats();e.innerHTML=`共 ${T.count()} 条 · <span style="color:${M.INFO};">I:${t.INFO}</span> <span style="color:${M.OK};">O:${t.OK}</span> <span style="color:${M.WARN};">W:${t.WARN}</span> <span style="color:${M.ERROR};">E:${t.ERROR}</span> <span style="color:${M.DEBUG};">D:${t.DEBUG}</span>`}
let A=null;function O(){const e=document.getElementById("duanju-status-box");if(!e||"none"===e.style.display)return;const n=D(),o=[];o.push(`URL          : ${location.href}`),o.push(`isRunning    : ${p}`),o.push(`shouldStop   : ${f.shouldStop}`),o.push("meta         : "+(n?"✅ 已解析":"❌ 未解析")),n&&(o.push(`  id         : ${n.id}`),o.push(`  name       : ${n.name}`),o.push(`  total      : ${n.total}`),o.push(`  currentEp  : ${n.currentEp}`)),o.push("--- 捕获统计 ---");let r=0;for(const[e,n]of t)r+=n.length,o.push(`  第${b(e)}集 : ${n.length} 条`);o.push(`捕获总数     : ${r}`),o.push(`结果集数     : ${U.length}`),o.push("--- 指纹头（自动推断） ---");try{const e=d(location.href);for(const[t,n]of Object.entries(e))o.push(`  ${t} : ${n}`)}catch(e){o.push(`  (读取失败: ${e.message})`)}o.push("--- DOM 探测 ---");const a=document.querySelectorAll(".play-ep-grid a.play-ep").length;o.push(`选集网格     : ${a} 个链接`);const i=document.querySelector(".play-rail__title-row h1")||document.querySelector("h1");o.push(`h1           : ${i?.textContent?.trim()||"(无)"}`);const l=document.querySelector("video");o.push(`video src    : ${l?.getAttribute("src")?.slice(0,60)||"(无)"}`),o.push("--- Performance ---");try{const e=performance.getEntriesByType("resource"),t=e.filter(e=>/\.m3u8/i.test(e.name));o.push(`资源条目数   : ${e.length}`),o.push(`.m3u8 条目数 : ${t.length}`)}catch(e){}e.textContent=o.join("\n")}
function D(){const e=r();if(!e)return null;let t="";const n=document.querySelectorAll(".play-rail__title-row h1, .play-rail h1, h1");for(const e of n){const n=(e.textContent||"").trim();if(n&&"播放"!==n&&n.length>1){t=n;break}}if(!t){const e=document.querySelector(".play-crumb .cur");e&&(t=e.textContent.trim())}t||(t=document.title.replace(/\s*[-|_·].*$/,"").trim()),t||(t="荔枝短剧");let o=0;if(document.querySelectorAll(".play-ep-grid a.play-ep").forEach(e=>{const t=e.getAttribute("href")?.match(/\/ep-(\d+)/);t&&(o=Math.max(o,parseInt(t[1],10)))}),!o){const e=document.querySelector(".play-rail__ep-head h2 span");if(e){const t=e.textContent.match(/(\d+)/);t&&(o=parseInt(t[1],10))}}return o||(o=e.ep),o<e.ep&&(o=e.ep),{id:e.id,total:o,currentEp:e.ep,name:t}}
let U=[];function C(){return U}function N(e,t){return e.map(e=>({url:`${location.origin}/drama/${t.id||"drama"}/ep-${e.ep}/`,title:`第${b(e.ep)}集`,timestamp:e.ep,epInfo:{start:e.ep,end:e.ep},baseTitle:t.name,videos:e.url?[e.url]:[],_error:e.error||null}))}
function L(e,t,n){const o=function(){let e=document.getElementById("duanju-ctxmenu");return e||(e=document.createElement("div"),e.id="duanju-ctxmenu",e.style.cssText="position:fixed;z-index:2147483647;background:#27272a;color:#e4e4e7;border:1px solid #3f3f46;border-radius:6px;padding:4px 0;min-width:280px;box-shadow:0 10px 30px rgba(0,0,0,0.65);font:12px/1.5 ui-monospace,SFMono-Regular,Menlo,monospace;display:none;user-select:none;",document.body.appendChild(e),document.addEventListener("click",()=>{e.style.display="none"},!0),document.addEventListener("scroll",()=>{e.style.display="none"},!0),window.addEventListener("blur",()=>{e.style.display="none"}),document.addEventListener("keydown",t=>{"Escape"===t.key&&(e.style.display="none")}),e)}();o.innerHTML=n.map((e,t)=>`<div class="duanju-ctx-item" data-idx="${t}" style="padding:6px 14px;cursor:pointer;white-space:nowrap;">${y(e.label)}</div>`).join(""),o.style.display="block",o.style.left="0px",o.style.top="0px";const r=o.getBoundingClientRect();let a=e,i=t;a+r.width>window.innerWidth-4&&(a=window.innerWidth-r.width-8),i+r.height>window.innerHeight-4&&(i=window.innerHeight-r.height-8),a<4&&(a=4),i<4&&(i=4),o.style.left=a+"px",o.style.top=i+"px",o.querySelectorAll(".duanju-ctx-item").forEach(e=>{e.onmouseenter=()=>e.style.background="#3f3f46",e.onmouseleave=()=>e.style.background="transparent",e.onclick=t=>{t.stopPropagation();try{n[+e.dataset.idx].onClick()}catch(e){console.error(e)}o.style.display="none"}})}function B(e,t,n){const o=t+".ts";return[{label:"📋 复制 m3u8 地址",onClick:()=>_(e).then(()=>P("✅ 已复制 m3u8 地址"))},{label:"📋 复制文件名",onClick:()=>_(o).then(()=>P("✅ 已复制文件名"))},{label:"📋 复制「文件名|地址」",onClick:()=>_(`${o}|${e}`).then(()=>P("✅ 已复制"))},{label:"📋 复制 Fluent-M3U8 条目",onClick:()=>_(S(t,e,n)).then(()=>P("✅ 已复制"))},{label:"📋 复制 N_m3u8DL-RE 命令",onClick:()=>_(function(e,t,n){const o=s.SAVE_DIR?s.SAVE_DIR.replace(/\\/g,"/"):"",r=[`N_m3u8DL-RE "${m(e)}"`];if(r.push(`--save-name "${m(t||"video")}"`),o&&r.push(`--save-dir "${m(o)}"`),s.EMBED_REFERER&&r.push(`--referer "${m(n||location.href)}"`),s.EMBED_USER_AGENT&&r.push(`-H "User-Agent: ${m(s.USER_AGENT)}"`),s.EMBED_COOKIE){const e=v();e&&r.push(`-H "Cookie: ${m(e)}"`)}return s.EMBED_ORIGIN&&r.push(`-H "Origin: ${m(w())}"`),r.join(" ")}(e,t,n)).then(()=>P("✅ 已复制"))},{label:"📋 复制指纹头（curl/工具用）",onClick:()=>{const t=d(e);_(Object.entries(t).map(([e,t])=>`${e}: ${t}`).join("\n")).then(()=>P("✅ 指纹头已复制"))}},{label:"🌐 在新标签页打开",onClick:()=>window.open(e,"_blank")}]}
function F(){let t=document.getElementById("duanju-panel");if(t&&t.dataset.lizVersion===e)return t;if(t)try{t.remove()}catch(e){}var n;t=document.createElement("div"),t.id="duanju-panel",t.dataset.lizVersion=e,t.style.cssText="position:fixed;top:12px;right:12px;z-index:2147483646;width:780px;max-width:94vw;max-height:90vh;overflow:auto;background:#18181b;color:#e4e4e7;font:12px/1.55 ui-monospace,Menlo,monospace;padding:14px;border-radius:10px;box-shadow:0 12px 48px rgba(0,0,0,0.75);border:1px solid #3f3f46;",t.innerHTML=`\n                <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">\n                    <b style="color:#fff;font-size:13px;">⚡ 荔枝短剧 · Fluent-M3U8 三字段</b>\n                    <button id="duanju-close" style="padding:3px 10px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:4px;">✕</button>\n                </div>\n                <div style="margin-bottom:10px;display:flex;align-items:center;flex-wrap:wrap;gap:8px;">\n                    <button id="duanju-start" style="padding:8px 18px;cursor:pointer;background:#2563eb;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🚀 开始爬取</button>\n                    <button id="duanju-current" style="padding:8px 18px;cursor:pointer;background:#7c3aed;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🎬 抓取当前页</button>\n                    <button id="duanju-stop" style="padding:8px 12px;cursor:pointer;background:#dc2626;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;display:none;">⏹ 停止</button>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-referer" type="checkbox" checked> Referer</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cdnauth" type="checkbox" ${s.EMBED_CDN_AUTH?"checked":""}> x-cdn-auth</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-ua" type="checkbox" checked> UA</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cookie" type="checkbox" checked> Cookie</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-origin" type="checkbox" checked> Origin</label>\n                    <span id="duanju-start-hint" style="color:#71717a;font-size:11px;flex-basis:100%;">就绪</span>\n                </div>\n                <div style="margin-bottom:10px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;flex:1;min-width:280px;">保存目录:\n                        <input id="duanju-savedir" type="text" value="${s.SAVE_DIR}" style="flex:1;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:4px 8px;font:inherit;">\n                    </label>\n                    <label style="color:#a1a1aa;font-size:11px;">M3U8 格式:\n                        <select id="duanju-m3u8-format" style="background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:3px 6px;font:inherit;">\n                            <option value="fluent" selected>Fluent-M3U8</option>\n                            <option value="n-m3u8dl-re">N_m3u8DL-RE</option>\n                            <option value="url-only">仅 URL</option>\n                        </select>\n                    </label>\n                </div>\n                <div style="display:flex;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">\n                    <button id="duanju-copy-m3u8" style="padding:6px 16px;cursor:pointer;background:#0891b2;color:#fff;border:none;border-radius:5px;font-weight:bold;font-size:12px;">📋 复制 m3u8</button>\n                    <button id="duanju-preview" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">预览</button>\n                    <button id="duanju-log-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📜 日志</button>\n                    <button id="duanju-debug-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#a1a1aa;border:none;border-radius:5px;">🐛 Debug: OFF</button>\n                    <button id="duanju-status-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📊 状态</button>\n                </div>\n                <div id="duanju-aux-bar" style="display:none;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">\n                    <button id="duanju-log-copy" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📋 复制日志</button>\n                    <button id="duanju-log-download" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">💾 下载</button>\n                    <button id="duanju-log-clear" style="padding:5px 12px;cursor:pointer;background:#7f1d1d;color:#e4e4e7;border:none;border-radius:5px;">🗑 清空日志</button>\n                    <label style="color:#a1a1aa;font-size:11px;cursor:pointer;"><input id="duanju-autoscroll" type="checkbox" checked> 自动滚动</label>\n                    <span id="duanju-log-count" style="color:#71717a;font-size:11px;align-self:center;"></span>\n                </div>\n                <div id="duanju-status" style="color:#a1a1aa;margin-bottom:6px;">就绪</div>\n                <div id="duanju-progress" style="display:none;margin-bottom:10px;">\n                    <div style="height:6px;background:#27272a;border-radius:3px;overflow:hidden;">\n                        <div id="duanju-progress-bar" style="height:100%;width:0%;background:linear-gradient(90deg,#2563eb,#16a34a);transition:width 0.15s;"></div>\n                    </div>\n                </div>\n                <div id="duanju-summary" style="margin-bottom:10px;color:#a1a1aa;"></div>\n                <div id="duanju-list"></div>\n                <pre id="duanju-preview-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:300px;overflow:auto;color:#4ade80;font-size:11px;white-space:pre-wrap;word-break:break-all;"></pre>\n                <pre id="duanju-log-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:360px;overflow:auto;font-size:11px;white-space:pre-wrap;word-break:break-all;line-height:1.5;"></pre>\n                <pre id="duanju-status-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:280px;overflow:auto;color:#67e8f9;font-size:11px;white-space:pre-wrap;word-break:break-all;line-height:1.5;"></pre>\n            `,document.body.appendChild(t),(n=t.querySelector("#duanju-list"))&&!n.__duanjuCtxBound&&(n.__duanjuCtxBound=!0,n.addEventListener("contextmenu",e=>{const t=e.target.closest(".duanju-video-row");if(!t)return;e.preventDefault(),e.stopPropagation();const n=t.dataset.videoUrl||"",o=t.dataset.videoName||"video",r=t.dataset.videoReferer||location.href;n&&L(e.clientX,e.clientY,B(n,o,r))})),
s.M3U8_TXT_FORMAT="fluent";try{const e=t.querySelector("#duanju-m3u8-format");if(e){const t=e.closest("label");t?t.style.display="none":e.style.display="none"}}catch(e){}G(),t.querySelector("#duanju-close").onclick=()=>t.remove(),t.querySelector("#duanju-start").onclick=()=>J(),t.querySelector("#duanju-stop").onclick=()=>{f.shouldStop=!0,T.warn("用户请求停止"),P("⏹ 已请求停止...")},t.querySelector("#duanju-current").onclick=()=>setTimeout(()=>Y(),0),t.querySelector("#duanju-referer").onchange=e=>{s.EMBED_REFERER=e.target.checked},t.querySelector("#duanju-ua").onchange=e=>{s.EMBED_USER_AGENT=e.target.checked},t.querySelector("#duanju-cookie").onchange=e=>{s.EMBED_COOKIE=e.target.checked},t.querySelector("#duanju-origin").onchange=e=>{s.EMBED_ORIGIN=e.target.checked,t.querySelector("#duanju-cdnauth").onchange=e=>{s.EMBED_CDN_AUTH=e.target.checked}},t.querySelector("#duanju-savedir").oninput=e=>{s.SAVE_DIR=e.target.value.trim()},t.querySelector("#duanju-m3u8-format").onchange=e=>{s.M3U8_TXT_FORMAT=e.target.value,P("✅ 格式已切换: "+s.M3U8_TXT_FORMAT)},t.querySelector("#duanju-copy-m3u8").onclick=()=>{const e=C();if(!e.length)return void alert("还没有爬取结果");const t=V(e);t.length?_(W(t)).then(()=>P("✅ 已复制")):alert("没有可导出的 m3u8 地址")},t.querySelector("#duanju-preview").onclick=()=>{const e=t.querySelector("#duanju-preview-box");if("block"===e.style.display)return void(e.style.display="none");const n=C(),o=z(n,s.M3U8_OUTPUT_SUFFIX);e.textContent=`[保存目录] ${s.SAVE_DIR}\n[M3U8 格式] ${s.M3U8_TXT_FORMAT}\n\n━━━ ${o} ━━━\n\n`+(W(V(n))||"(空)"),e.style.display="block"};const o=t.querySelector("#duanju-aux-bar"),r=t.querySelector("#duanju-log-box"),a=t.querySelector("#duanju-status-box"),i=t.querySelector("#duanju-log-toggle"),l=t.querySelector("#duanju-debug-toggle"),c=t.querySelector("#duanju-status-toggle");function u(){const e="block"===r.style.display||"block"===a.style.display;o.style.display=e?"flex":"none"}i.onclick=()=>{const e="block"!==r.style.display;r.style.display=e?"block":"none",i.style.background=e?"#1e3a8a":"#3f3f46",u(),e&&(j(),I())},l.onclick=()=>{const e=!T.debugEnabled;T.setDebug(e),l.textContent="🐛 Debug: "+(e?"ON":"OFF"),l.style.color=e?"#4ade80":"#a1a1aa",l.style.background=e?"#14532d":"#3f3f46"},c.onclick=()=>{const e="block"!==a.style.display;a.style.display=e?"block":"none",c.style.background=e?"#1e3a8a":"#3f3f46",u(),e&&(O(),A||(A=setInterval(O,500)))},t.querySelector("#duanju-log-copy").onclick=()=>{const e=T.toText();e?_(e).then(()=>{T.info("日志已复制"),P("✅ 日志已复制")}):alert("暂无日志")},t.querySelector("#duanju-log-download").onclick=()=>{const e=T.toText();if(!e)return void alert("暂无日志");const t=new Blob([e],{type:"text/plain;charset=utf-8"}),n=URL.createObjectURL(t),o=new Date,r=e=>String(e).padStart(2,"0"),a=`liz_log_${o.getFullYear()}${r(o.getMonth()+1)}${r(o.getDate())}_${r(o.getHours())}${r(o.getMinutes())}${r(o.getSeconds())}.txt`,i=document.createElement("a");i.href=n,i.download=a,document.body.appendChild(i),i.click(),setTimeout(()=>{URL.revokeObjectURL(n),i.remove()},1e3),T.info(`日志已下载：${a}`)},t.querySelector("#duanju-log-clear").onclick=()=>{if(!confirm("确定清空所有日志？"))return;const e=T.count();T.clear(),T.info(`已清空 ${e} 条日志`),P("🗑 日志已清空")};const d=t.querySelector("#duanju-autoscroll");return d.checked=T.autoScroll,d.onchange=e=>T.setAutoScroll(e.target.checked),t}function P(e){const t=document.getElementById("duanju-status");t&&(t.textContent=e)}function q(e,t){const n=document.getElementById("duanju-progress"),o=document.getElementById("duanju-progress-bar");n&&o&&(n.style.display="block",o.style.width=(t>0?Math.round(100*e/t):0)+"%")}function G(){const e=document.getElementById("duanju-progress");e&&(e.style.display="none")}function H(e){const t=document.getElementById("duanju-start"),n=document.getElementById("duanju-current"),o=document.getElementById("duanju-stop"),r=document.getElementById("duanju-start-hint");t&&(e?(t.disabled=!0,t.textContent="⏳ 爬取中...",t.style.background="#525252",n&&(n.disabled=!0,n.style.opacity="0.5"),o&&(o.style.display="inline-block"),r&&(r.textContent="正在通过 iframe 加载每集并扫描 Performance...")):(t.disabled=!1,t.textContent="🚀 开始爬取",t.style.background="#2563eb",n&&(n.disabled=!1,n.style.opacity="1"),o&&(o.style.display="none"),r&&(r.textContent="点击按钮开始抓取全部集 m3u8"),G()))}
function z(e,t=""){return function(e){if(!e)return"untitled";let t=String(e).replace(/[<>:"/\\|?*\x00-\x1F]/g,"_").replace(/\s+/g," ").replace(/^[\s.]+|[\s.]+$/g,"").trim();return/^(CON|PRN|AUX|NUL|COM\d|LPT\d)$/i.test(t)&&(t="_"+t),t.length>80&&(t=t.slice(0,80).trim()),t||"untitled"}(function(e){const t=e.map(e=>(e.baseTitle||"").trim()).filter(Boolean);if(!t.length)return"荔枝短剧";let n=t[0];for(let e=1;e<t.length;e++){let o=0;for(;o<n.length&&o<t[e].length&&n[o]===t[e][o];)o++;if(n=n.slice(0,o).trim(),!n)break}return n=n.replace(/[\s\-_·,，。.、:：]+$/,""),n&&n.length>=2?n:t[0]}(e))+(t||"")+s.OUTPUT_EXT}function X(e){const t=e.baseTitle||"",n=`第${b(e.seq)}集`;return t?`${t} ${e.original||n}`:e.original||n}function V(e){const t=[];for(const n of e){const e=(n.videos||[]).filter(E);if(!e.length)continue;const o=n.url||location.href,{start:r=0,end:a=0}=n.epInfo||{},i=r>0&&a>=r,l=i&&r===a,s=n.baseTitle||"";for(let n=0;n<e.length;n++){let a=0,c="";l&&e.length>1?(a=r,c=x(e[n],n),c&&(c="_"+c)):i&&(a=r+n);const u=a>0?`第${b(a)}集${c}`:"",d={url:e[n],seq:a>0?a:n+1,original:u,baseTitle:s,referer:o,name:""};d.name=X(d),t.push(d)}}return t}function W(e){const t=s.SAVE_DIR?s.SAVE_DIR.replace(/\\/g,"/"):"";return e.map(e=>{const n=e.name||"video",o=e.referer||location.href;switch(s.M3U8_TXT_FORMAT){case"n-m3u8dl-re":{const r=[e.url,`--save-name "${m(n)}"`];if(t&&r.push(`--save-dir "${m(t)}"`),s.EMBED_REFERER&&r.push(`--referer "${m(o)}"`),s.EMBED_USER_AGENT&&r.push(`-H "User-Agent: ${m(s.USER_AGENT)}"`),s.EMBED_COOKIE){const e=v();e&&r.push(`-H "Cookie: ${m(e)}"`)}return s.EMBED_ORIGIN&&r.push(`-H "Origin: ${m(w())}"`),r.join(" ")}case"url-only":return e.url;default:return S(n,e.url,o)}}).join("\n")}
function K(e){const t=document.getElementById("duanju-list"),n=document.getElementById("duanju-summary");if(!t)return;const o=V(e),r=new Map;o.forEach(e=>r.set(e.url,e));const a=e.length?z(e,s.M3U8_OUTPUT_SUFFIX):"—";let i="";e.forEach((e,t)=>{i+='<div style="margin-bottom:12px;padding-bottom:10px;border-bottom:1px solid #27272a;">';const n=(e.videos||[]).filter(E),o=n.length&&r.get(n[0])?.name||e.title,a=n.length?"✅":e._error?"❌":"⏳";i+=`<div style="color:#fbbf24;font-weight:bold;">${a} [${t+1}] ${y(o)}</div>`,n.length?n.forEach(t=>{const n=r.get(t),o=n?n.name+".ts":"video.ts",a=n&&n.referer||e.url||location.href;i+=`<div class="duanju-video-row" data-video-url="${y(t)}" data-video-name="${y(n?n.name:"video")}" data-video-referer="${y(a)}" style="margin-left:6px;word-break:break-all;cursor:context-menu;padding:2px 4px;">\n                            <span style="color:#22d3ee;font-weight:bold;">${y(o)}</span>\n                            <div style="color:#4ade80;margin-left:6px;">${y(t)}</div>\n                        </div>`}):e._error?i+=`<div style="color:#f87171;margin-left:6px;font-size:11px;">❌ ${y(e._error)}</div>`:i+='<div style="color:#71717a;margin-left:6px;font-size:11px;">等待抓取…</div>',i+="</div>"}),t.innerHTML=i;const l=e.filter(e=>(e.videos||[]).some(E)).length,c=e.length-l;n.innerHTML=`\n                <span style="color:#4ade80;">✓ ${l}</span> / <span style="color:#f87171;">✗ ${c}</span> · 共 ${e.length} 集 ·\n                <span style="color:#22d3ee;">${o.length}</span> 条<br>\n                <span style="color:#e4e4e7;">📄 文件名: </span><span style="color:#22d3ee;">${y(a)}</span>\n                <span style="color:#71717a;">(${o.length} 行 · ${y(s.M3U8_TXT_FORMAT)})</span>\n            `,function(e){U=e||[];try{GM_setValue("liz_current",JSON.stringify(U))}catch(e){}}(e),I()}
async function Y(){if(!g){g=!0;try{F();const e=D();if(!e)return void alert("请进入某集播放页（URL 需包含 /drama/{id}/ep-{n}/）");P("⏳ 扫描 Performance 中..."),l();let n=t.get(e.currentEp)||[];for(let o=0;o<20&&!n.length;o++)await h(s.PERFORMANCE_POLL_MS),l(),n=t.get(e.currentEp)||[],n.length||P(`⏳ 等待 m3u8 出现... (${Math.round(.6*(o+1))}s)`);if(!n.length)return T.warn(`第${b(e.currentEp)}集 仍未捕获。请先点击页面播放按钮，等视频开始播放后再试。`),void P("⚠️ 未捕获 m3u8，请先点击页面播放按钮");K(N([{ep:e.currentEp,url:n[0]}],e)),T.ok(`抓取当前页 · 第${e.currentEp}集 · ${n[0].slice(0,90)}`),P(`✅ 第${e.currentEp}集已提取`)}finally{g=!1}}}
async function J(){if(p)return;F();const e=D();if(!e)return T.error("无法解析剧集信息"),void P("❌ 请进入播放页");T.info("══════════════════════════════════════"),T.info(`🚀 开始 | ${e.name} | ID=${e.id} | 总集=${e.total} | 当前=${e.currentEp}`),p=!0,f.shouldStop=!1,H(!0),q(0,e.total);const n=performance.now();l();const o=[];let r=0;const a=t.get(e.currentEp)||[];a.length?(o.push({ep:e.currentEp,url:a[0]}),T.ok(`第${b(e.currentEp)}集 ✅ [主窗口 Performance]`),r++,q(r,e.total)):T.warn(`第${b(e.currentEp)}集 ⚠️ 主窗口尚未捕获，将走 iframe`);const i=function(e){const t=new Map;document.querySelectorAll(".play-ep-grid a.play-ep").forEach(e=>{const n=e.getAttribute("href"),o=n?.match(/\/ep-(\d+)/);o&&t.set(parseInt(o[1],10),new URL(n,location.origin).href)});const n=[];for(let o=1;o<=e.total;o++)n.push({ep:o,url:t.get(o)||`${location.origin}/drama/${e.id||"drama"}/ep-${o}/`});return n}(e).filter(t=>t.ep!==e.currentEp||!a.length),c=i.map(({ep:t,url:n})=>async()=>{if(f.shouldStop)return r++,q(r,e.total),{ep:t,url:null,error:"已取消"};P(`⚡ ${r}/${e.total} · iframe 抓取第${b(t)}集...`);const o=await(a=n,i=t,new Promise(e=>{const t=document.createElement("iframe");t.style.cssText="position:fixed;left:-9999px;top:-9999px;width:1280px;height:720px;border:0;visibility:hidden;",t.src=a;let n=!1;const o=[];let r=null,l=null;const c=a=>{if(!n){n=!0,r&&clearTimeout(r),l&&window.removeEventListener("message",l);try{t.remove()}catch(e){}T.debug(`iframe 完成 · 第${i}集 · ${a} · 捕获=${o.length}`),e(o)}};l=e=>{e.data&&"liz-m3u8"===e.data.type&&e.data.ep===i&&(o.includes(e.data.url)||o.push(e.data.url),r&&clearTimeout(r),r=setTimeout(()=>c("captured"),s.IFRAME_SETTLE_MS))},window.addEventListener("message",l),t.addEventListener("load",()=>{try{const e=t.contentDocument;if(!e)return;setTimeout(()=>{try{const t=e.querySelector('.player__play, .vp-center button[aria-label="播放"]');t&&t.click()}catch(e){}},200)}catch(e){}}),setTimeout(()=>c("timeout"),s.IFRAME_TIMEOUT_MS),document.body.appendChild(t)}));var a,i;return r++,q(r,e.total),o.length?(T.ok(`第${b(t)}集 ✅ [iframe]`),{ep:t,url:o[0]}):(T.warn(`第${b(t)}集 ⚠️ iframe 未捕获`),{ep:t,url:null,error:"iframe 未捕获"})}),u=await async function(e,t){const n=[],o=[];for(const r of t){const a=Promise.resolve().then(()=>r());if(n.push(a),e<=t.length){const t=a.then(()=>o.splice(o.indexOf(t),1),()=>o.splice(o.indexOf(t),1));o.push(t),o.length>=e&&await Promise.race(o)}}return Promise.all(n)}(s.CONCURRENCY,c);o.push(...u),o.sort((e,t)=>e.ep-t.ep),K(N(o,e));const d=o.filter(e=>e.url).length,g=((performance.now()-n)/1e3).toFixed(1);T.info(`📊 完成: 成功 ${d}/${o.length} · 用时 ${g}s`),P(`✅ ${d}/${o.length} 集 · ${g}s`),p=!1,H(!1),f.shouldStop=!1}
function Q(){if(!document.body)return void setTimeout(Q,100);T.load(),F();const t=document.getElementById("duanju-debug-toggle");t&&(t.textContent="🐛 Debug: "+(T.debugEnabled?"ON":"OFF"),t.style.color=T.debugEnabled?"#4ade80":"#a1a1aa",t.style.background=T.debugEnabled?"#14532d":"#3f3f46");const n=document.getElementById("duanju-autoscroll");n&&(n.checked=T.autoScroll),T.info(`面板就绪 (${e}) | ${location.host}${location.pathname}`);
try{const e=d(location.href);T.debug("指纹头:\n"+Object.entries(e).map(([e,t])=>`  ${e}: ${t}`).join("\n"))}catch(e){}window.addEventListener("liz-m3u8",e=>{const{ep:t}=e.detail||{};T.ok(`捕获 · 第${b(t)}集 m3u8`),P(`✅ 第${t}集已捕获，可点「抓取当前页」`)}),i(),setTimeout(l,800),setTimeout(l,2e3);let o=0;const r=setInterval(()=>{o++;const e=D();if(e){clearInterval(r),T.info(`就绪 | ${e.name} | ${e.total}集 | 当前${e.currentEp}集`),P(`就绪 · ${e.name} · 共${e.total}集`);const t=document.getElementById("duanju-start-hint");t&&(t.textContent="点击「开始爬取」批量抓取（iframe 模式）")}else o>60&&(clearInterval(r),T.warn("meta 解析超时，请确认在 /drama/{id}/ep-{n}/ 页面"),P("⚠️ 请进入播放页"))},100)}GM_registerMenuCommand("🎬 抓取当前页视频",()=>{F(),Y()}),GM_registerMenuCommand("🚀 打开面板 / 抓取全部集",()=>{F(),J()}),GM_registerMenuCommand("🐛 切换 Debug 模式",()=>{F(),T.setDebug(!T.debugEnabled);const e=document.getElementById("duanju-debug-toggle");e&&(e.textContent="🐛 Debug: "+(T.debugEnabled?"ON":"OFF"),e.style.color=T.debugEnabled?"#4ade80":"#a1a1aa",e.style.background=T.debugEnabled?"#14532d":"#3f3f46")}),GM_registerMenuCommand("📜 导出日志到剪贴板",()=>{F();const e=T.toText();e?_(e).then(()=>{T.info("日志已复制"),alert("日志已复制（"+T.count()+" 条）")}):alert("暂无日志")}),"loading"===document.readyState?document.addEventListener("DOMContentLoaded",Q):Q()}(),
(/(?:^|\.)agvibdto\.cc$/.test(e)||/(?:^|\.)yeguodj\.com$/.test(e)||/(?:^|\.)jtzatly\.cn$/.test(e))&&/* 野果模块：与 config/野果短剧.js 同步，勿单独改这里 */(function () {
    'use strict';

    const IS_IFRAME = (function () {
        try { return window.top !== window.self; } catch (e) { return true; }
    })();
    if (IS_IFRAME) return;

    // ==================== 配置 ====================
    // 版本号只留一处：init 日志、状态面板都读它，避免改了 @version 却还打印旧版本号
    const SCRIPT_VERSION = '18.10';

    const CONFIG = {
        EPISODE_WAIT_MS: 10000,
        EPISODE_WAIT_AD_MS: 25000,
        EPISODE_POLL_MS: 30,
        NAV_TIMEOUT_MS: 4000,
        NAV_VERIFY_TIMEOUT_MS: 4000,
        NAV_SETTLE_MS: 120,
        NAV_DRAWER_WAIT_MS: 1600,
        AD_CLEAN_INTERVAL: 300,
        AD_CLEAN_EPISODES: [1],
        POPUP_AD_INTERVAL: 1500,
        POPUP_AD_THROTTLE: 100,
        RENDER_EVERY_N: 3,
        RESTORE_ORIGINAL_EP: true,

        // ★ 新增：自动关闭“前往下载页”弹窗
        AUTO_CLOSE_DOWNLOAD_POPUP: true,   // 是否自动点击“前往下载页”按钮
        DOWNLOAD_POPUP_TEXT: '前往下载页',   // 按钮文本
        DOWNLOAD_POPUP_CLICK_GAP: 1200,     // 同一按钮最小点击间隔
        DOWNLOAD_POPUP_BLOCK_NAV: true,     // 点击时是否禁止打开新网页

        TXT_NAMING: 'title-ep',
        M3U8_TXT_FORMAT: 'fluent',
        M3U8_FIELDS: ['name', 'url', 'full-request'],
        M3U8_FIELD_SEP: '#',
        OUTPUT_EXT: '.txt',
        M3U8_OUTPUT_SUFFIX: '_m3u8',
        PAD_WIDTH: 2,
        SAVE_DIR: 'E:/Downloads',
        EMBED_REFERER: true,
        EMBED_USER_AGENT: true,
        USER_AGENT: navigator.userAgent || 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/154.0.0.0 Safari/537.36',
        EMBED_COOKIE: true,
        EMBED_ORIGIN: true,
        EMBED_CDN_AUTH: false,

        LOG_MAX_MEM: 2000,
        LOG_MAX_PERSIST: 500,
    };

    let isRunning = false;
    const state = { shouldStop: false, currentEp: 0, currentCrawlEp: 0 };

    // ==================== 基础工具 ====================
    const sleep = ms => new Promise(r => setTimeout(r, ms));
    function escapeHtml(s) {
        return String(s == null ? '' : s).replace(/[&<>"']/g, c => ({
            '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
        }[c]));
    }
    function escapeCmdArg(s) { return String(s == null ? '' : s).replace(/"/g, '\\"'); }
    function pad(n) { return String(n).padStart(CONFIG.PAD_WIDTH, '0'); }
    function sanitizeFilename(name) {
        if (!name) return 'untitled';
        let s = String(name).replace(/[<>:"/\\|?*\x00-\x1F]/g, '_').replace(/\s+/g, ' ')
            .replace(/^[\s.]+|[\s.]+$/g, '').trim();
        if (/^(CON|PRN|AUX|NUL|COM\d|LPT\d)$/i.test(s)) s = '_' + s;
        if (s.length > 80) s = s.slice(0, 80).trim();
        return s || 'untitled';
    }
    function isM3u8Url(url) { return /\.m3u8(?:\?|#|$)/i.test(url || ''); }
    function detectQuality(url, index) {
        if (!url) return '';
        const m1 = url.match(/(\d{3,4})[pP](?:\.m3u8|\?|\/|$)/);
        if (m1) return m1[1] + 'p';
        const m2 = url.match(/[_\-/](1080|720|540|480|360)(?:[_\-/.]|$)/);
        if (m2) return m2[1] + 'p';
        return index > 0 ? ('v' + (index + 1)) : '';
    }
    function copyToClipboard(text) {
        if (navigator.clipboard?.writeText) return navigator.clipboard.writeText(text);
        return new Promise((resolve, reject) => {
            const ta = document.createElement('textarea');
            ta.value = text;
            ta.style.cssText = 'position:fixed;top:-1000px;left:-1000px;opacity:0;';
            document.body.appendChild(ta); ta.select();
            try { document.execCommand('copy'); resolve(); } catch (e) { reject(e); }
            document.body.removeChild(ta);
        });
    }
    function getCurrentCookies() { try { return document.cookie || ''; } catch { return ''; } }
    function getCurrentOrigin() { return location.origin; }
    function getCdnAuthFieldValue() { return ''; }
    // ★ 完整请求：请求行 + 全部请求头（供 Fluent-M3U8 第 6 列使用）
    function getFullRequest(url, referer) {
        const parts = [];
        let u = null;
        try { u = new URL(url || location.href, location.href); } catch (e) {}
        parts.push('GET ' + (u ? u.href : (url || '')) + ' HTTP/1.1');
        if (u) parts.push('Host: ' + u.host);
        parts.push('Referer: ' + (referer || location.href));
        try { parts.push('User-Agent: ' + (CONFIG.USER_AGENT || navigator.userAgent || '')); } catch (e) {}
        try { const ck = document.cookie || ''; if (ck) parts.push('Cookie: ' + ck); } catch (e) {}
        try { parts.push('Origin: ' + location.origin); } catch (e) {}
        // 浏览器指纹头（荔枝/柚子具备）
        try {
            if (typeof getFingerprintHeaders === 'function') {
                const fp = getFingerprintHeaders(url);
                for (const k in fp) { if (fp[k] != null && fp[k] !== '') parts.push(k + ': ' + fp[k]); }
            }
        } catch (e) {}
        // CDN 认证头（橙果/黄瓜/黄果具备）
        try {
            if (typeof getCdnAuth === 'function') {
                const a = getCdnAuth();
                if (a && a.key && a.value) parts.push(a.key + ': ' + a.value);
            }
        } catch (e) {}
        return parts.join('; ');
    }



    function buildM3u8Line(name, url, referer) {
        const fieldMap = {
            name: name || 'video',
            url,
            referer: CONFIG.EMBED_REFERER ? (referer || location.href) : '',
            ua: CONFIG.EMBED_USER_AGENT ? CONFIG.USER_AGENT : '',
            cookie: CONFIG.EMBED_COOKIE ? getCurrentCookies() : '',
            'full-request': getFullRequest(url, referer),
        };
        return (CONFIG.M3U8_FIELDS || ['name', 'url'])
            .map(k => fieldMap[k] != null ? String(fieldMap[k]) : '')
            .join(CONFIG.M3U8_FIELD_SEP || '#');
    }

    // ==================== 日志系统 ====================
    const LOG_COLORS = {
        INFO:  '#93c5fd',
        OK:    '#4ade80',
        WARN:  '#fbbf24',
        ERROR: '#f87171',
        DEBUG: '#a1a1aa',
    };

    const CrawlLog = {
        entries: [],
        debugEnabled: false,
        autoScroll: true,
        _saveTimer: null,

        _fmt(ts) {
            const d = new Date(ts);
            const p = n => String(n).padStart(2, '0');
            return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ` +
                   `${p(d.getHours())}:${p(d.getMinutes())}:${p(d.getSeconds())}`;
        },

        add(level, msg) {
            if (level === 'DEBUG' && !this.debugEnabled) return;

            const entry = { ts: Date.now(), level, msg: String(msg) };
            this.entries.push(entry);
            if (this.entries.length > CONFIG.LOG_MAX_MEM) {
                this.entries.splice(0, this.entries.length - CONFIG.LOG_MAX_MEM);
            }
            const lvl = String(level || 'INFO').padEnd(5);
            console.log(`[野果] [${lvl}] ${msg}`);
            scheduleLogRender();
            this._scheduleSave();
        },
        info(msg)  { this.add('INFO',  msg); },
        ok(msg)    { this.add('OK',    msg); },
        warn(msg)  { this.add('WARN',  msg); },
        error(msg) { this.add('ERROR', msg); },
        debug(msg) { this.add('DEBUG', msg); },

        setDebug(enabled) {
            this.debugEnabled = !!enabled;
            try { GM_setValue('2048ai_debug', !!enabled); } catch (e) {}
            this.add('INFO', `Debug 模式已 ${enabled ? '开启' : '关闭'}`);
            scheduleLogRender();
        },
        setAutoScroll(enabled) {
            this.autoScroll = !!enabled;
            try { GM_setValue('2048ai_autoscroll', !!enabled); } catch (e) {}
        },

        _scheduleSave() {
            if (this._saveTimer) return;
            this._saveTimer = setTimeout(() => {
                this._saveTimer = null;
                this.save();
            }, 1500);
        },
        save() {
            try {
                const tail = this.entries.slice(-CONFIG.LOG_MAX_PERSIST);
                GM_setValue('2048ai_logs', JSON.stringify(tail));
            } catch (e) {}
        },
        load() {
            try {
                const arr = JSON.parse(GM_getValue('2048ai_logs', '[]'));
                if (Array.isArray(arr)) {
                    this.entries = arr.filter(e => e && e.ts && typeof e.msg === 'string');
                }
            } catch (e) { this.entries = []; }
            try { this.debugEnabled = !!GM_getValue('2048ai_debug', false); } catch (e) {}
            try { this.autoScroll = GM_getValue('2048ai_autoscroll', true) !== false; } catch (e) {}
        },
        clear() {
            this.entries = [];
            try { GM_setValue('2048ai_logs', '[]'); } catch (e) {}
            scheduleLogRender();
        },
        toText() {
            return this.entries.map(e => {
                const lvl = String(e.level || 'INFO').padEnd(5);
                return `[${this._fmt(e.ts)}] [${lvl}] ${e.msg}`;
            }).join('\n');
        },
        count() { return this.entries.length; },
        stats() {
            const s = { INFO: 0, OK: 0, WARN: 0, ERROR: 0, DEBUG: 0 };
            for (const e of this.entries) {
                if (s[e.level] != null) s[e.level]++;
            }
            return s;
        },
    };

    let _logRenderPending = false;
    function scheduleLogRender() {
        if (_logRenderPending) return;
        _logRenderPending = true;
        requestAnimationFrame(() => {
            _logRenderPending = false;
            renderLogBox();
            updateLogStatsLabel();
        });
    }

    function renderLogBox() {
        const box = document.getElementById('duanju-log-box');
        if (!box || box.style.display === 'none') return;

        if (!CrawlLog.entries.length) {
            box.innerHTML = '<span style="color:#71717a;">(暂无日志)</span>';
            return;
        }
        const html = CrawlLog.entries.map(e => {
            const c = LOG_COLORS[e.level] || '#e4e4e7';
            const ts = CrawlLog._fmt(e.ts);
            const lvl = String(e.level || 'INFO').padEnd(5);
            return `<span style="color:#525252;">[${ts}]</span> ` +
                   `<span style="color:${c};">[${lvl}]</span> ` +
                   `<span style="color:#e4e4e7;">${escapeHtml(e.msg)}</span>`;
        }).join('\n');
        box.innerHTML = html;
        if (CrawlLog.autoScroll) box.scrollTop = box.scrollHeight;
    }

    function updateLogStatsLabel() {
        const el = document.getElementById('duanju-log-count');
        if (!el) return;
        const s = CrawlLog.stats();
        el.innerHTML =
            `共 ${CrawlLog.count()} 条 · ` +
            `<span style="color:${LOG_COLORS.INFO};">I:${s.INFO}</span> ` +
            `<span style="color:${LOG_COLORS.OK};">O:${s.OK}</span> ` +
            `<span style="color:${LOG_COLORS.WARN};">W:${s.WARN}</span> ` +
            `<span style="color:${LOG_COLORS.ERROR};">E:${s.ERROR}</span> ` +
            `<span style="color:${LOG_COLORS.DEBUG};">D:${s.DEBUG}</span>`;
    }

    // ==================== 状态框（实时） ====================
    let _statusTimer = null;
    function renderStatusBox() {
        const box = document.getElementById('duanju-status-box');
        if (!box || box.style.display === 'none') return;
        const lines = [];
        lines.push(`URL           : ${location.href}`);
        lines.push(`isRunning     : ${isRunning}`);
        lines.push(`shouldStop    : ${state.shouldStop}`);
        lines.push(`currentCrawlEp: ${state.currentCrawlEp}`);
        lines.push(`dramaId       : ${TRACKER.dramaId || '(空)'}`);
        lines.push(`byEp.size     : ${TRACKER.byEp.size}`);
        lines.push(`丢弃(邻集预取): ${TRACKER.dropped} 个 | 收集暂停: ${TRACKER.paused ? '是' : '否'}`);
        lines.push(`当前集(URL)   : ${currentEpFromUrl()}`);
        lines.push(`自动关闭下载弹窗: ${CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP ? '✅ 开启' : '❌ 关闭'}`);
        if (TRACKER.byEp.size) {
            const parts = [];
            const sorted = Array.from(TRACKER.byEp.entries()).sort((a, b) => a[0] - b[0]);
            for (const [ep, set] of sorted) {
                parts.push(`ep${pad(ep)}=${set.size}`);
            }
            lines.push(`m3u8 分布     : ${parts.join('  ')}`);
        }
        lines.push(`--- DOM 探测 ---`);
        lines.push(`页面形态      : ${isPlayPage() ? '播放页' : '详情页'} | 选集剧 ID: ${getDramaIdFromEpisodeLinks() || '(未识别)'}`);
        lines.push(`全部剧集导航  : ${document.querySelectorAll('nav[aria-label="全部剧集"] a[href]').length} 个链接`);
        lines.push(`选集 DOM 集数 : ${collectEpisodeNumbersFromGrid().size} 集`);
        lines.push(`episode-list  : ${document.querySelectorAll('.episode-list a[href]').length} 个链接（旧版）`);
        lines.push(`全部 <a href> : ${document.querySelectorAll('a[href]').length} 个`);
        lines.push(`选集按钮      : ${findSelectButton() ? '✅ 有' : '❌ 无'}`);
        lines.push(`全 N 集 UI    : ${getTotalEpisodesFromUI() || '(未找到)'}`);
        lines.push(`DPlayer       : ${document.querySelector('.dplayer') ? '✅ 有' : '❌ 无'}`);
        lines.push(`<video> src   : ${(() => {
            const v = document.querySelector('video');
            if (!v) return '(无 video)';
            const s = v.src || '';
            return s.length > 80 ? s.slice(0, 80) + '…' : (s || '(空)');
        })()}`);
        lines.push(`广告监控      : ${_popupAdTimer ? '✅ 运行中' : '❌ 未启动'}`);
        box.textContent = lines.join('\n');
    }
    function startStatusTimer() {
        if (_statusTimer) return;
        _statusTimer = setInterval(renderStatusBox, 500);
    }

    // ==================== URL 解析 ====================
    const EPISODE_RE = /\/drama\/video\/(\d+)(?:\/ep-(\d+))?\/?/;
    function parseEpisodeInfo(href) {
        if (!href) return null;
        const m = String(href).match(EPISODE_RE);
        if (!m) return null;
        return { dramaId: m[1], episode: m[2] ? parseInt(m[2], 10) : 1 };
    }
    // 播放器节点上直接写着当前剧 ID（data-video_type_id），URL 被改写成别的前缀时靠它兜底
    function getDramaIdFromPlayer() {
        try {
            const el = document.querySelector('.dplayer[data-video_type_id]');
            const id = el && el.getAttribute('data-video_type_id');
            return id && /^\d+$/.test(id) ? id : null;
        } catch (e) { return null; }
    }
    function getCurrentDramaId() {
        const info = parseEpisodeInfo(location.pathname);
        if (info && info.dramaId) return info.dramaId;
        const fromPlayer = getDramaIdFromPlayer();
        if (fromPlayer) return fromPlayer;
        // 详情页（/drama/detail/<id>/）既没有集号也没有播放器，只能从选集链接的多数票反推
        return getDramaIdFromEpisodeLinks();
    }
    // 详情页没有播放器，也就永远不会有 m3u8 请求；起爬前必须先落到播放页
    function isPlayPage() {
        return /\/drama\/video\//.test(location.pathname) || !!document.querySelector('.dplayer');
    }
    function getCurrentEpisode() {
        const info = parseEpisodeInfo(location.pathname);
        return info ? info.episode : 0;
    }
    function buildEpisodeUrl(dramaId, ep) {
        const base = location.origin + '/drama/video/' + dramaId + '/';
        return ep === 1 ? base : base + 'ep-' + ep + '/';
    }
    function buildEpisodePath(dramaId, ep) {
        const base = '/drama/video/' + dramaId + '/';
        return ep === 1 ? base : base + 'ep-' + ep + '/';
    }

    // ==================== m3u8 收集器 ====================
    // byEp   : 集号 → Set<完整 URL>（带 auth_key，下游直接拿去下载）
    // seen   : 归一化 URL（去掉 query）→ 集号。同一个地址只归属第一次出现它的那一集
    // epHash : 集号 → 主视频 hash（如 /videos5/<32位>/）。锁定后只放行同 hash 的地址
    // dropped: 被判定为「邻集预取」丢掉的次数，仅用于状态面板诊断
    const TRACKER = {
        byEp: new Map(), seen: new Map(), epHash: new Map(),
        dropped: 0, onChange: null, dramaId: null, paused: false,
        sawHash: false      // 是否见过 /videos5/<hash>/ 正规结构（决定要不要信别名地址）
    };

    function trackerCheckDrama() {
        const cur = getCurrentDramaId();
        if (cur && cur !== TRACKER.dramaId) {
            TRACKER.byEp.clear();
            TRACKER.seen.clear();
            TRACKER.epHash.clear();
            TRACKER.dropped = 0;
            TRACKER.sawHash = false;
            TRACKER.dramaId = cur;
            CrawlLog.debug(`切换剧集 ID=${cur}，清空 m3u8 收集器`);
        }
        return cur;
    }

    // ★ 实时刷新：抓到一条就立刻画到列表里。
    // 原来 TRACKER.onChange 声明了却从来没有订阅者（永远是 null），
    // 「抓到」到「显示」之间只剩 updateProgress 每 3 集一次的节流，
    // 于是前两集面板一直空白（第一集往往要 5~10 秒），看起来就像脚本没在抓。
    let _liveResultsMap = null;      // 当前这轮爬取的 resultsMap 引用
    let _liveRenderTimer = null;
    function buildLiveResults() {
        if (!_liveResultsMap) return null;
        return Array.from(_liveResultsMap.values()).map(r => {
            const set = TRACKER.byEp.get(r.epInfo.start);
            return { ...r, videos: set ? Array.from(set) : [] };
        });
    }
    function scheduleLiveRender() {
        if (!_liveResultsMap || _liveRenderTimer) return;
        _liveRenderTimer = setTimeout(() => {
            _liveRenderTimer = null;
            const rs = buildLiveResults();
            if (rs) scheduleRender(rs);
        }, 80);
    }
    TRACKER.onChange = () => { try { scheduleLiveRender(); } catch (e) {} };

    // 归一化：auth_key 每次请求都会刷新，同一集同一视频的地址只差 query
    function normUrl(u) {
        try {
            const x = new URL(u, location.origin);
            return x.origin + x.pathname;
        } catch (e) { return String(u); }
    }
    // 视频指纹。站点有两条投递通道，都要算"身份"：
    //   /videos5/<32位hex>/<同名>.m3u8  —— 主通道（绝大多数集）
    //   /m3m/<长hex>.m3u8               —— 备用通道（部分集只走这条）
    // 注意：/m3m/ 不是广告。实测第 5 集播放器 XHR 的就是 m3m，video.duration=469s 且真在播，
    // 之前把它当贴片一律丢弃，正是"获取不完全"的原因之一。广告由通道过滤挡（见 trackerAddByEpisode）。
    function videoHash(u) {
        const s = String(u);
        const m = s.match(/\/videos5\/([0-9a-f]{32})\//i);
        if (m) return 'v5:' + m[1].toLowerCase();
        const k = s.match(/\/m3m\/([0-9a-f]{32,})\.m3u8/i);
        if (k) return 'm3:' + k[1].toLowerCase();
        return '';
    }
    function isPrimaryHash(h) { return typeof h === 'string' && h.indexOf('v5:') === 0; }


    // 去掉所有「无 hash 的别名地址」。两个时机调用：确认本站有正规结构时、
    // 以及别名第二次出现在别的集时（后者说明它本身就是跨集共用资源）
    function purgeAliasUrls() {
        for (const [e, s] of [...TRACKER.byEp]) {
            for (const u of [...s]) {
                if (!videoHash(u)) s.delete(u);
            }
            if (s.size === 0) {
                TRACKER.byEp.delete(e);
                TRACKER.epHash.delete(e);
            }
        }
    }

    // 归属裁决：返回 true 表示这条地址应记入 ep，false 表示是邻集预取 / 重复，丢弃
    function claimEpisode(ep, abs) {
        const key = normUrl(abs);
        const known = TRACKER.seen.get(key);
        if (known === ep) return false;                       // 同集同地址（auth_key 刷新）
        if (known != null) {
            // 无 hash 的别名路径（如 /m3m/<长hex>.m3u8）会在相邻好几集里反复出现，
            // 那是跨集共用的贴片资源，不是任何一集的正片 —— 从所有集里连同旧记录一起摘掉
            if (!videoHash(abs)) purgeAliasUrls();
            TRACKER.dropped++;
            return false;                                      // 已被别的集认领
        }

        const hash = videoHash(abs);
        const mine = TRACKER.epHash.get(ep);

        // 无 hash 的地址：只要本站已确认有 /videos5/<hash>/ 正规结构，就一律当噪声丢弃。
        // 保留兜底 —— 万一哪天站点改版、整站都不再带 hash，还能照常抓（sawHash 为假）
        if (!hash) {
            if (TRACKER.sawHash) { TRACKER.dropped++; return false; }
        } else if (!TRACKER.sawHash) {
            // 第一次见到正规结构：之前按兜底收下的别名地址全部作废
            TRACKER.sawHash = true;
            purgeAliasUrls();
        }

        // 该视频 hash 已被别的集锁定 → 播放器在给邻集预取
        if (hash) {
            for (const [e, h] of TRACKER.epHash) {
                if (h === hash && e !== ep) { TRACKER.dropped++; return false; }
            }
        }
        // 当前集已锁定主视频：只放行同 hash 的地址（多码率变体）
        if (mine && hash !== mine) {
            // 例外：先锁到的是 m3m 备用通道、现在来了 videos5 主通道 —— 说明前面那条是贴片，
            // 整集改记主通道（否则导出的 txt 里这一集会下成广告）
            if (isPrimaryHash(hash) && !isPrimaryHash(mine)) {
                TRACKER.byEp.delete(ep);
                CrawlLog.debug(`第${pad(ep)}集 改用主通道（原 m3m 作废）`);
            } else {
                TRACKER.dropped++;
                return false;
            }
        }
        if (hash) TRACKER.epHash.set(ep, hash);

        TRACKER.seen.set(key, ep);
        return true;
    }

    function trackerAddByEpisode(ep, rawUrl, chan) {
        if (!ep) return;
        if (!rawUrl || typeof rawUrl !== 'string') return;
        if (/^blob:|^data:|^about:|^chrome/i.test(rawUrl)) return;
        if (!/\.m3u8(\?|#|$)/i.test(rawUrl)) return;
        // ★ 通道裁决：播放器"正在播的那条"走 XMLHttpRequest，邻集预取一律走 fetch。
        // 实测 9 集：每集恰好 1 个 XHR，其余 6~8 个全是 fetch 预取。
        // 不按通道筛就只能靠到达顺序猜归属，而预取顺序与集号无关（点第 1 集时预取里
        // 已经带了第 6 集的流），必错。
        if (chan !== 'xhr') { TRACKER.dropped++; return; }
        trackerCheckDrama();
        let abs = rawUrl;
        if (abs.startsWith('//')) abs = location.protocol + abs;
        else if (abs.startsWith('/')) abs = location.origin + abs;
        // 播放器切集时会同时预取前后几集，时间窗内抓到的地址大半不属于当前集。
        // 不裁决的话每集都挂着十几个 URL，导出的 txt 会把相邻集重复下好几遍。
        if (!claimEpisode(ep, abs)) return;

        let set = TRACKER.byEp.get(ep);
        if (!set) { set = new Set(); TRACKER.byEp.set(ep, set); }
        set.add(abs);
        if (set.size === 1) {
            CrawlLog.info(`第${pad(ep)}集 捕获主视频 m3u8: ${abs.length > 120 ? abs.slice(0, 120) + '…' : abs}`);
        } else {
            CrawlLog.debug(`第${pad(ep)}集 +1 m3u8 (共 ${set.size}): ${abs.length > 100 ? abs.slice(0, 100) + '…' : abs}`);
        }
        if (TRACKER.onChange) TRACKER.onChange();
    }

    // ==================== Hook：抓 m3u8 ====================
    (function installHooks() {
        const onUrl = (url, chan) => {
            if (TRACKER.paused) return;
            if (!url || !/\.m3u8/i.test(url)) return;
            // 归属以「当前 URL」为准，而不是 currentCrawlEp：
            // SPA 切集是「先改 URL、再走播放接口、最后才拉流」，等流回来时 URL 已经指向目标集，
            // 比脚本自己记账（要等 settle 后才切回）更实时，也不会因为它没来得及切而记错集。
            let ep = currentEpFromUrl();
            if (!ep) ep = state.currentCrawlEp;
            if (!ep) {
                const info = parseEpisodeInfo(location.pathname);
                ep = info ? info.episode : 0;
            }
            if (ep) trackerAddByEpisode(ep, url, chan);
        };
        try {
            const _fetch = window.fetch;
            if (typeof _fetch === 'function') {
                const _fetchStr = _fetch.toString();
                const wrappedFetch = function () {
                    try {
                        const a0 = arguments[0];
                        const u = typeof a0 === 'string' ? a0 : (a0 && a0.url);
                        if (u) onUrl(u, 'fetch');
                    } catch (e) {}
                    return _fetch.apply(this, arguments);
                };
                try { wrappedFetch.toString = () => _fetchStr; } catch (e) {}
                try { Object.defineProperty(wrappedFetch, 'name', { value: 'fetch', configurable: true }); } catch (e) {}
                window.fetch = wrappedFetch;
            }
        } catch (e) {}
        try {
            const _open = XMLHttpRequest.prototype.open;
            const _openStr = _open.toString();
            const wrappedOpen = function (m, url) {
                try { if (url) onUrl(url, 'xhr'); } catch (e) {}
                return _open.apply(this, arguments);
            };
            try { wrappedOpen.toString = () => _openStr; } catch (e) {}
            XMLHttpRequest.prototype.open = wrappedOpen;
        } catch (e) {}
        setTimeout(() => CrawlLog.info('Hook 已安装（fetch + XHR）'), 0);
    })();

    // ==================== 广告清理 ====================
    const AD_CONTAINER_SELS = [
        '[data-testid="short-drama-countdown-ad"]',
        '[data-testid*="countdown-ad"]',
        '[class*="countdown-ad"]',
    ];
    const AD_CLOSE_SELS = [
        '[data-testid="short-drama-countdown-ad-skip"]',
        '[data-testid*="ad-skip"]',
        '[class*="skip-ad"]',
        '[class*="ad-skip"]',
        '[class*="home-bottom-popup-close"]',
        '[class*="return-home-icon-close"]',
        '[class*="return-home-close-button"]',
    ];

    function simulateClick(el) {
        if (!el) return;
        const opt = { bubbles: true, cancelable: true, view: window };
        try { el.dispatchEvent(new PointerEvent('pointerdown', opt)); } catch (e) {}
        try { el.dispatchEvent(new MouseEvent('mousedown', opt)); } catch (e) {}
        try { el.dispatchEvent(new PointerEvent('pointerup', opt)); } catch (e) {}
        try { el.dispatchEvent(new MouseEvent('mouseup', opt)); } catch (e) {}
        try { el.click(); } catch (e) {}
    }

    // ★ 新增：禁止导航的模拟点击（用于“前往下载页”按钮）
    function simulateClickNoNav(el) {
        if (!el) return false;

        // 向上寻找真正的可点击容器
        let target = el;
        for (let i = 0; i < 4 && target.parentElement; i++) {
            const tag = target.tagName;
            const role = target.getAttribute('role');
            if (target.onclick || role === 'button' || tag === 'BUTTON' || tag === 'A') break;
            target = target.parentElement;
        }

        const rect = target.getBoundingClientRect();
        const x = rect.left + rect.width / 2;
        const y = rect.top + rect.height / 2;

        const base = {
            bubbles: true, cancelable: true, composed: true, view: window,
            clientX: x, clientY: y, screenX: x, screenY: y,
            button: 0, buttons: 1, pointerId: 1, isPrimary: true, pointerType: 'mouse'
        };

        // 临时拦截同步导航
        const origOpen = window.open;
        const origAssign = window.location.assign;
        const origReplace = window.location.replace;
        let intercepted = false;

        if (CONFIG.DOWNLOAD_POPUP_BLOCK_NAV) {
            window.open = function () { intercepted = true; return null; };
            try {
                window.location.assign = function () { intercepted = true; };
                window.location.replace = function () { intercepted = true; };
            } catch (e) {}
        }

        try {
            const events = ['pointerover', 'pointerenter', 'pointerdown', 'mousedown', 'pointerup', 'mouseup', 'click'];
            for (const type of events) {
                let ev;
                try {
                    if (type.startsWith('pointer') && window.PointerEvent) {
                        ev = new PointerEvent(type, base);
                    } else {
                        ev = new MouseEvent(type, base);
                    }
                } catch (e) {
                    ev = document.createEvent('MouseEvents');
                    ev.initEvent(type, true, true);
                }
                // 对 click 阻止默认导航（链接跳转/表单提交）
                if (type === 'click' && CONFIG.DOWNLOAD_POPUP_BLOCK_NAV) {
                    ev.preventDefault();
                }
                target.dispatchEvent(ev);
            }
        } finally {
            if (CONFIG.DOWNLOAD_POPUP_BLOCK_NAV) {
                window.open = origOpen;
                try {
                    window.location.assign = origAssign;
                    window.location.replace = origReplace;
                } catch (e) {}
            }
        }

        return intercepted;
    }

    function clickCloseAd() {
        for (const sel of AD_CLOSE_SELS) {
            try { document.querySelectorAll(sel).forEach(el => simulateClick(el)); } catch (e) {}
        }
        for (const sel of AD_CONTAINER_SELS) {
            try { document.querySelectorAll(sel).forEach(el => { try { el.remove(); } catch (e) {} }); } catch (e) {}
        }
    }

    // ==================== 弹窗类广告清理 ====================
    const HARD_AD_SELECTORS = [
        '[data-testid="short-drama-countdown-ad"]',
        '[data-testid*="countdown-ad"]',
        '[class*="countdown-ad"]',
        '[class*="floating-icon-ad"]',
        '[class*="home-bottom-popup"]',
        '[class*="return-home-modal"]',
        'aside[aria-label*="推广"]',
        'aside[aria-label*="广告"]',
        '[aria-label*="推广入口"]',
        '[aria-label*="广告入口"]',
        'a[data-event="ad_click"][data-ad_type="banner"]',
    ];
    const SOFT_AD_SELECTORS = [
        '[class*="popup-ad"]',
        '[class*="ad-popup"]',
        '[class*="ad-modal"]',
        '[class*="ad-overlay"]',
        '[class*="ad-banner"]',
        '[class*="ad-wrapper"]',
        '[id*="ad-popup"]',
        '[id*="ad-modal"]',
        '[id*="ad-overlay"]',
        '[data-testid*="ad-modal"]',
        '[data-testid*="ad-popup"]',
        '[data-testid*="ad-overlay"]',
    ];
    const PROTECT_SELECTORS = [
        '#duanju-panel',
        '#duanju-ctxmenu',
        '.video-js',
        '.portrait-video-player',
        '.short-drama-player-view__main',
        '.short-drama-player-view__titlebar',
        '.episode-list',
        '.dplayer',
        'header',
        'nav',
        'footer',
    ];

    function isProtected(el) {
        if (!el) return true;
        for (const sel of PROTECT_SELECTORS) {
            try { if (el.closest(sel)) return true; } catch (e) {}
        }
        return false;
    }

    // ★ 新增：查找“前往下载页”按钮
    function findDownloadPopupButton() {
        const target = (CONFIG.DOWNLOAD_POPUP_TEXT || '').replace(/\s+/g, '');
        if (!target) return null;
        const candidates = document.querySelectorAll(
            'button, a, div, span, p, [role="button"], [class*="btn"], [class*="button"]'
        );
        for (const el of candidates) {
            if (!isProbablyVisible(el)) continue;
            const txt = (el.textContent || '').replace(/\s+/g, '');
            if (txt !== target) continue;
            // 检查是否最深层（避免外层容器命中）
            let hasDeeper = false;
            for (const child of el.children) {
                if ((child.textContent || '').replace(/\s+/g, '') === target) {
                    hasDeeper = true; break;
                }
            }
            if (hasDeeper) continue;
            return el;
        }
        return null;
    }

    // ★ 新增：节流点击“前往下载页”
    let _lastDownloadClickTs = 0;
    function clickDownloadPopupButton() {
        if (!CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP) return false;
        const now = Date.now();
        if (now - _lastDownloadClickTs < CONFIG.DOWNLOAD_POPUP_CLICK_GAP) return false;

        const btn = findDownloadPopupButton();
        if (!btn) return false;

        _lastDownloadClickTs = now;
        const intercepted = simulateClickNoNav(btn);
        CrawlLog.info(`🎯 检测到「${CONFIG.DOWNLOAD_POPUP_TEXT}」按钮，已自动点击${intercepted ? '（拦截到跳转）' : ''}`);
        return true;
    }

    function removePopupAds() {
        // ★ 先尝试点击“前往下载页”按钮（在删除弹窗元素之前）
        try { clickDownloadPopupButton(); } catch (e) {}

        let removed = 0;
        for (const sel of HARD_AD_SELECTORS.concat(SOFT_AD_SELECTORS)) {
            try {
                document.querySelectorAll(sel).forEach(el => {
                    if (isProtected(el)) return;
                    try { el.remove(); removed++; } catch (e) {}
                });
            } catch (e) {}
        }
        if (removed > 0) CrawlLog.debug(`移除 ${removed} 个弹窗广告元素`);
        return removed;
    }

    let _popupAdTimer = null;
    let _popupAdObserver = null;
    let _popupAdScanScheduled = false;

    function schedulePopupAdScan() {
        if (_popupAdScanScheduled) return;
        _popupAdScanScheduled = true;
        setTimeout(() => {
            _popupAdScanScheduled = false;
            removePopupAds();
        }, CONFIG.POPUP_AD_THROTTLE || 100);
    }

    function startPopupAdWatcher() {
        removePopupAds();
        if (!_popupAdTimer) {
            _popupAdTimer = setInterval(removePopupAds, CONFIG.POPUP_AD_INTERVAL || 1500);
        }
        if (!_popupAdObserver) {
            try {
                _popupAdObserver = new MutationObserver((mutations) => {
                    for (const m of mutations) {
                        if (m.addedNodes && m.addedNodes.length > 0) {
                            schedulePopupAdScan();
                            return;
                        }
                    }
                });
                _popupAdObserver.observe(document.documentElement || document.body, {
                    childList: true, subtree: true,
                });
            } catch (e) {}
        }
        CrawlLog.info('弹窗广告监控已启动');
    }

    // ==================== 剧集/标题提取 ====================
    function extractDramaTitle() {
        try {
            const h1 = document.querySelector('main h1, section h1, h1');
            if (h1) { const t = h1.textContent.trim(); if (t) return t; }
        } catch (e) {}
        try {
            const crumb = document.querySelector('nav[aria-label="面包屑"] li:last-child span');
            if (crumb && crumb.textContent.trim()) return crumb.textContent.trim();
        } catch (e) {}
        try {
            return (document.title || '')
                .replace(/\s*[-|_·—]\s*(野果短剧|2048ai).*$/i, '')
                .replace(/\s*第\s*\d+\s*集.*$/i, '').trim();
        } catch (e) { return ''; }
    }

    // 选集容器的候选选择器，按可靠性排序：
    //   1) sr-only 的「全部剧集」导航 —— 服务端直出、抽屉没展开也在，是唯一 100% 可靠的来源
    //   2) 右侧选集抽屉（aside）—— 新版把 6 列 grid 直接放在 aside 里，外面没有 .episode-list 包裹了
    //   3) .episode-list —— 详情页（/drama/detail/<id>/）与老版播放页共用这套 6 列 grid
    const EP_GRID_SELECTORS = [
        'nav[aria-label="全部剧集"] a[href]',
        'aside a[href*="/drama/video/"]',
        '.episode-list a[href]',
    ];

    function collectEpisodeNumbersFromGrid() {
        const groups = collectEpisodeGroups();
        if (!groups.size) return new Set();
        const cur = getCurrentDramaId();
        if (cur && groups.has(cur)) return groups.get(cur);
        // 详情页常见：URL 里还挂着上部剧的 ID，选集容器里才是本页真正要爬的那部 —— 取链接最多的
        const best = getDramaIdFromEpisodeLinks();
        if (!best) return new Set();
        if (cur && best !== cur) CrawlLog.warn(`选集剧 ID=${best} 与页面 ID=${cur} 不一致，按选集为准`);
        return groups.get(best);
    }

    // 选集容器按剧 ID 分组：容器里会混进「推荐位别的剧」，分组后由调用方决定信哪一组
    function collectEpisodeGroups() {
        const empty = new Map();
        try {
            for (const sel of EP_GRID_SELECTORS) {
                const nodes = document.querySelectorAll(sel);
                if (!nodes.length) continue;
                const g = new Map();
                nodes.forEach(a => {
                    const info = parseEpisodeInfo(a.getAttribute('href'));
                    if (!info) return;
                    if (!g.has(info.dramaId)) g.set(info.dramaId, new Set());
                    g.get(info.dramaId).add(info.episode);
                });
                if (g.size) return g;   // 这一级已拿到有效链接，不再往下试
            }
        } catch (e) {}
        return empty;
    }

    // 选集容器里链接最多的剧 ID —— 详情页 URL 不带剧 ID 时，这是唯一可靠的来源
    function getDramaIdFromEpisodeLinks() {
        let best = null, bestN = -1;
        for (const [id, set] of collectEpisodeGroups()) {
            if (set.size > bestN) { best = id; bestN = set.size; }
        }
        return best;
    }

    function isSpaReady() {
        try {
            return !!(document.querySelector('nav[aria-label="全部剧集"] a[href]') ||
                      document.querySelector('.episode-list a[href]') ||
                      document.querySelector('.dplayer') ||
                      document.querySelector('h1'));
        } catch (e) { return false; }
    }

    // ==================== 抽屉/可见性辅助 ====================
    function isProbablyVisible(el) {
        if (!el) return false;
        try {
            const style = window.getComputedStyle(el);
            if (style.display === 'none' || style.visibility === 'hidden') return false;
            if (parseFloat(style.opacity) === 0) return false;
            let p = el.parentElement;
            while (p) {
                const ps = window.getComputedStyle(p);
                if (ps.display === 'none' || ps.visibility === 'hidden') return false;
                p = p.parentElement;
            }
            return true;
        } catch (e) { return true; }
    }

    function findSelectButton() {
        try {
            const btns = document.querySelectorAll('button');
            for (const b of btns) {
                if (isProbablyVisible(b) && /选集/.test(b.textContent || '')) return b;
            }
            for (const b of btns) {
                if (/选集\s*全/.test(b.textContent || '')) return b;
            }
        } catch (e) {}
        return null;
    }

    function getTotalEpisodesFromUI() {
        try {
            // 播放页：「选集 全 N 集」抽屉按钮
            const btns = document.querySelectorAll('button');
            for (const b of btns) {
                const m = (b.textContent || '').match(/全\s*(\d+)\s*集/);
                if (m) return parseInt(m[1], 10);
            }
            // 详情页没有这个按钮，集数写在标题旁的短标签里（「已更新至9集」）。
            // 只认 main 内、文本很短的节点，避免命中简介 / 剧评正文里的数字
            for (const el of document.querySelectorAll('main span, main p, main h2, main h3')) {
                const t = (el.textContent || '').trim();
                if (!t || t.length > 24) continue;
                const m = t.match(/(?:已?更新至|全|共)\s*第?\s*(\d+)\s*集/);
                if (m) return parseInt(m[1], 10);
            }
        } catch (e) {}
        return 0;
    }

    function findEpisodeButton(ep, dramaId) {
        if (!dramaId) dramaId = getCurrentDramaId();
        if (!dramaId) return null;
        const targetPath = buildEpisodePath(dramaId, ep).replace(/\/$/, '');
        let anyMatch = null;
        try {
            for (const a of document.querySelectorAll('a[href]')) {
                let path = a.getAttribute('href') || '';
                try { path = new URL(path, location.origin).pathname; } catch (e) {}
                if (path.replace(/\/$/, '') === targetPath) {
                    if (!anyMatch) anyMatch = a;
                    if (isProbablyVisible(a)) return a;
                }
            }
        } catch (e) {}
        return anyMatch;
    }

    async function waitForUrlPath(targetPath, timeoutMs) {
        const deadline = Date.now() + timeoutMs;
        const target = targetPath.replace(/\/$/, '');
        while (Date.now() < deadline) {
            if (state.shouldStop) return false;
            if (location.pathname.replace(/\/$/, '') === target) return true;
            await sleep(50);
        }
        return false;
    }

    async function extractAllEpisodeNumbers() {
        const eps = new Set();
        collectEpisodeNumbersFromGrid().forEach(n => eps.add(n));
        const domCount = eps.size;
        const total = getTotalEpisodesFromUI();
        // sr-only 导航偶尔只直出前几集，UI 的「全 N 集」反而更全：取两者较大值补全，
        // 多出来的集号去下时没有 m3u8 会自然跳过，不会污染结果
        if (total > 0 && total > domCount) {
            for (let i = 1; i <= total; i++) eps.add(i);
            CrawlLog.info(`选集 DOM ${domCount} 集 / UI 共 ${total} 集，按 ${total} 集补全`);
        } else if (domCount > 0) {
            CrawlLog.info(`从选集 DOM 读取到 ${domCount} 集`);
        }
        return Array.from(eps).sort((a, b) => a - b);
    }

    // ==================== 主动导航（三层兜底） ====================
    function currentEpFromUrl() {
        const info = parseEpisodeInfo(location.pathname);
        return info ? info.episode : 0;
    }

    function forceNavigate(path) {
        CrawlLog.debug(`pushState → ${path}`);
        try {
            history.pushState({}, '', path);
            try { window.dispatchEvent(new PopStateEvent('popstate', { state: {} })); } catch (e) {}
            try { window.dispatchEvent(new HashChangeEvent('hashchange')); } catch (e) {}
            try { window.dispatchEvent(new Event('locationchange')); } catch (e) {}
        } catch (e) {
            CrawlLog.warn('forceNavigate 失败: ' + e.message);
        }
    }

    async function navigateToEpisode(dramaId, ep, force) {
        if (state.shouldStop) return false;
        const beforeUrl = location.pathname;
        const targetPath = buildEpisodePath(dramaId, ep);
        if (currentEpFromUrl() === ep) {
            if (!force) {
                CrawlLog.debug(`第${pad(ep)}集 已在目标 URL，无需导航`);
                return true;
            }
            // force：脚本注入晚于播放器（扩展是在页面起来后才注入 config 脚本），
            // 这一集的 m3u8 早就请求完了，SPA 不会为同一个 URL 再发一次。
            // 先点走再点回，逼播放器销毁重建、重新拉流。
            //
            // 必须"点击"而不是 pushState：实测点第 2 集→点回第 1 集，两集各自都发出了
            // XHR（70197a06 / 5236c4d5）；而 pushState + popstate 一个请求都不会发，
            // 绕了等于没绕 —— 这正是首集拿到别集地址的根源。
            const away = ep === 1 ? 2 : 1;
            const awayPath = buildEpisodePath(dramaId, away);
            CrawlLog.debug(`第${pad(ep)}集 已在此页但需重载，先绕到第 ${away} 集`);
            state.currentCrawlEp = away;   // 绕行期间抓到的是 away 的流，别记到 ep 头上
            const awayBtn = findEpisodeButton(away, dramaId);
            if (awayBtn && isProbablyVisible(awayBtn)) simulateClick(awayBtn);
            else forceNavigate(awayPath);
            const awayOk = await waitForUrlPath(awayPath, CONFIG.NAV_TIMEOUT_MS);
            if (awayOk) await sleep(CONFIG.NAV_SETTLE_MS);
            if (state.shouldStop) { state.currentCrawlEp = ep; return false; }

            // 点回目标集：播放器重建后才会重新请求本集的流
            const backBtn = findEpisodeButton(ep, dramaId);
            if (awayOk && backBtn && isProbablyVisible(backBtn)) {
                simulateClick(backBtn);
                if (await waitForUrlPath(targetPath, CONFIG.NAV_TIMEOUT_MS)) {
                    await sleep(CONFIG.NAV_SETTLE_MS);
                    state.currentCrawlEp = ep;
                    CrawlLog.debug(`第${pad(ep)}集 绕行重载成功`);
                    return true;
                }
            }
            state.currentCrawlEp = ep;
            CrawlLog.warn(`第${pad(ep)}集 绕行未生效，继续走常规导航`);
        }

        CrawlLog.debug(`第${pad(ep)}集 导航开始 | 从 ${beforeUrl} → ${targetPath}`);

        let btn = findEpisodeButton(ep, dramaId);
        if (btn && isProbablyVisible(btn)) {
            CrawlLog.debug(`第${pad(ep)}集 [1] 找到可见链接，点击`);
            simulateClick(btn);
            if (await waitForUrlPath(targetPath, CONFIG.NAV_TIMEOUT_MS)) {
                await sleep(CONFIG.NAV_SETTLE_MS);
                CrawlLog.debug(`第${pad(ep)}集 [1] 成功（用时 ${CONFIG.NAV_TIMEOUT_MS}ms 内）`);
                return true;
            }
            CrawlLog.debug(`第${pad(ep)}集 [1] 点击未生效 → 尝试 [2]`);
        } else {
            CrawlLog.debug(`第${pad(ep)}集 [1] 未找到可见链接`);
        }

        const selectBtn = findSelectButton();
        if (selectBtn) {
            CrawlLog.debug(`第${pad(ep)}集 [2] 点击「选集」按钮，等待抽屉`);
            simulateClick(selectBtn);
            let found = null;
            const deadline = Date.now() + (CONFIG.NAV_DRAWER_WAIT_MS || 1600);
            while (Date.now() < deadline) {
                if (state.shouldStop) return false;
                found = findEpisodeButton(ep, dramaId);
                if (found && isProbablyVisible(found)) break;
                await sleep(80);
            }
            if (found && isProbablyVisible(found)) {
                CrawlLog.debug(`第${pad(ep)}集 [2] 抽屉中找到链接，点击`);
                simulateClick(found);
                if (await waitForUrlPath(targetPath, CONFIG.NAV_TIMEOUT_MS)) {
                    await sleep(CONFIG.NAV_SETTLE_MS);
                    CrawlLog.debug(`第${pad(ep)}集 [2] 成功`);
                    return true;
                }
                CrawlLog.debug(`第${pad(ep)}集 [2] 抽屉点击未生效 → 尝试 [3]`);
            } else {
                CrawlLog.debug(`第${pad(ep)}集 [2] 抽屉打开但未找到链接`);
            }
        } else {
            CrawlLog.debug(`第${pad(ep)}集 [2] 未找到「选集」按钮`);
        }

        CrawlLog.debug(`第${pad(ep)}集 [3] fallback pushState`);
        forceNavigate(targetPath);
        if (await waitForUrlPath(targetPath, CONFIG.NAV_VERIFY_TIMEOUT_MS)) {
            await sleep(CONFIG.NAV_SETTLE_MS);
            CrawlLog.debug(`第${pad(ep)}集 [3] 成功`);
            return true;
        }

        CrawlLog.warn(`第${pad(ep)}集 三层导航全部失败（当前 ${location.pathname}）`);
        return false;
    }

    // ==================== 等 m3u8 ====================
    async function waitForEpisodeM3u8(ep, timeoutMs) {
        const deadline = Date.now() + timeoutMs;
        const shouldClean = CONFIG.AD_CLEAN_EPISODES.includes(ep);
        let lastClean = 0;
        const pollMs = shouldClean ? 60 : CONFIG.EPISODE_POLL_MS;
        const t0 = Date.now();

        while (Date.now() < deadline) {
            if (state.shouldStop) return false;
            const set = TRACKER.byEp.get(ep);
            if (set && set.size > 0) {
                CrawlLog.debug(`第${pad(ep)}集 命中 m3u8（等待 ${Date.now() - t0}ms）`);
                return true;
            }
            const now = Date.now();
            if (shouldClean && now - lastClean >= CONFIG.AD_CLEAN_INTERVAL) {
                lastClean = now;
                clickCloseAd();
            }
            await sleep(pollMs);
        }
        CrawlLog.debug(`第${pad(ep)}集 等待 m3u8 结束（超时）`);
        return false;
    }

    // ==================== 命令构造 ====================
    function buildNM3u8dlreCommand(url, name, referer) {
        const saveDir = CONFIG.SAVE_DIR ? CONFIG.SAVE_DIR.replace(/\\/g, '/') : '';
        const parts = [`N_m3u8DL-RE "${escapeCmdArg(url)}"`];
        parts.push(`--save-name "${escapeCmdArg(name || 'video')}"`);
        if (saveDir) parts.push(`--save-dir "${escapeCmdArg(saveDir)}"`);
        if (CONFIG.EMBED_REFERER) parts.push(`--referer "${escapeCmdArg(referer || location.href)}"`);
        if (CONFIG.EMBED_USER_AGENT) parts.push(`-H "User-Agent: ${escapeCmdArg(CONFIG.USER_AGENT)}"`);
        if (CONFIG.EMBED_COOKIE) { const ck = getCurrentCookies(); if (ck) parts.push(`-H "Cookie: ${escapeCmdArg(ck)}"`); }
        if (CONFIG.EMBED_ORIGIN) parts.push(`-H "Origin: ${escapeCmdArg(getCurrentOrigin())}"`);
        return parts.join(' ');
    }

    // ==================== 右键菜单 ====================
    function ensureContextMenu() {
        let menu = document.getElementById('duanju-ctxmenu');
        if (menu) return menu;
        menu = document.createElement('div');
        menu.id = 'duanju-ctxmenu';
        menu.style.cssText = `position:fixed;z-index:2147483647;background:#27272a;color:#e4e4e7;border:1px solid #3f3f46;border-radius:6px;padding:4px 0;min-width:240px;box-shadow:0 10px 30px rgba(0,0,0,0.65);font:12px/1.5 ui-monospace,SFMono-Regular,Menlo,monospace;display:none;user-select:none;`;
        document.body.appendChild(menu);
        document.addEventListener('click', () => { menu.style.display = 'none'; }, true);
        document.addEventListener('contextmenu', (e) => { if (!e.target.closest('#duanju-ctxmenu')) menu.style.display = 'none'; }, true);
        document.addEventListener('scroll', () => { menu.style.display = 'none'; }, true);
        window.addEventListener('blur', () => { menu.style.display = 'none'; });
        document.addEventListener('keydown', (e) => { if (e.key === 'Escape') menu.style.display = 'none'; });
        return menu;
    }
    function showContextMenu(x, y, items) {
        const menu = ensureContextMenu();
        menu.innerHTML = items.map((it, i) => `<div class="duanju-ctx-item" data-idx="${i}" style="padding:6px 14px;cursor:pointer;white-space:nowrap;">${escapeHtml(it.label)}</div>`).join('');
        menu.style.display = 'block'; menu.style.left = '0px'; menu.style.top = '0px';
        const rect = menu.getBoundingClientRect();
        let left = x, top = y;
        if (left + rect.width > window.innerWidth - 4) left = window.innerWidth - rect.width - 8;
        if (top + rect.height > window.innerHeight - 4) top = window.innerHeight - rect.height - 8;
        if (left < 4) left = 4; if (top < 4) top = 4;
        menu.style.left = left + 'px'; menu.style.top = top + 'px';
        menu.querySelectorAll('.duanju-ctx-item').forEach(el => {
            el.onmouseenter = () => el.style.background = '#3f3f46';
            el.onmouseleave = () => el.style.background = 'transparent';
            el.onclick = (ev) => {
                ev.stopPropagation();
                const idx = +el.dataset.idx;
                try { items[idx].onClick(); } catch (e) { console.error(e); }
                menu.style.display = 'none';
            };
        });
    }
    function buildContextItemsForUrl(url, name, referer) {
        const filename = name + '.ts';
        return [
            { label: '📋 复制 m3u8 地址', onClick: () => copyToClipboard(url).then(() => setStatus('✅ 已复制 m3u8 地址')) },
            { label: '📋 复制文件名', onClick: () => copyToClipboard(filename).then(() => setStatus('✅ 已复制文件名')) },
            { label: '📋 复制「文件名|地址」', onClick: () => copyToClipboard(`${filename}|${url}`).then(() => setStatus('✅ 已复制')) },
            { label: '📋 复制 Fluent-M3U8 条目', onClick: () => copyToClipboard(buildM3u8Line(name, url, referer)).then(() => setStatus('✅ 已复制')) },
            { label: '📋 复制 N_m3u8DL-RE 命令', onClick: () => copyToClipboard(buildNM3u8dlreCommand(url, name, referer)).then(() => setStatus('✅ 已复制')) },
            { label: '🌐 在新标签页打开', onClick: () => { window.open(url, '_blank'); } },
        ];
    }
    function bindListContextMenu(listEl) {
        if (!listEl || listEl.__duanjuCtxBound) return;
        listEl.__duanjuCtxBound = true;
        listEl.addEventListener('contextmenu', (e) => {
            const row = e.target.closest('.duanju-video-row');
            if (!row) return;
            e.preventDefault(); e.stopPropagation();
            const url = row.dataset.videoUrl || '';
            const name = row.dataset.videoName || 'video';
            const referer = row.dataset.videoReferer || location.href;
            if (!url) return;
            showContextMenu(e.clientX, e.clientY, buildContextItemsForUrl(url, name, referer));
        });
    }

    // ==================== 存储节流 ====================
    let _lastResultsCache = [];
    let _saveTimer = null;
    function getCachedResults() { return _lastResultsCache; }
    function persistResults(results, immediate) {
        _lastResultsCache = results || [];
        if (immediate) {
            if (_saveTimer) { clearTimeout(_saveTimer); _saveTimer = null; }
            try { GM_setValue('2048ai_current', JSON.stringify(_lastResultsCache)); } catch (e) {}
            return;
        }
        if (_saveTimer) return;
        _saveTimer = setTimeout(() => {
            _saveTimer = null;
            try { GM_setValue('2048ai_current', JSON.stringify(_lastResultsCache)); } catch (e) {}
        }, 800);
    }

    // ==================== UI 面板 ====================
    let renderPending = false, pendingResults = null;
    let panelUserClosed = false;   // 用户点 ✕ 主动关掉的面板，渲染自愈时不要偷偷弹回来
    function scheduleRender(results) {
        pendingResults = results;
        if (renderPending) return;
        renderPending = true;
        // ★ 原来只用 requestAnimationFrame 这一个通道，问题有两个：
        //   1) 标签页不可见 / 窗口最小化时 rAF 会被浏览器暂停，回调永不到达；
        //   2) renderPending 一旦置 true 就没人复位，后续每一集的 scheduleRender 全被挡掉，
        //      表现就是「第一次爬取列表一直空着，直到重开一轮才一次性刷出来」。
        // 改成 setTimeout 主通道（不受可见性影响），rAF 仅作对齐刷新的加速通道，
        // 两者都带 renderPending 守卫，先到先渲染、后到直接作废。
        const flush = () => {
            if (!renderPending) return;
            renderPending = false;
            const r = pendingResults;
            pendingResults = null;
            if (!r) return;
            try { renderResults(r); }
            catch (e) { try { console.error('[renderResults]', e); } catch (_) {} }
        };
        try { setTimeout(flush, 0); } catch (e) { flush(); }
        try {
            if (typeof requestAnimationFrame === 'function') requestAnimationFrame(() => { if (renderPending) flush(); });
        } catch (e) {}
    }

    function ensurePanel() {
        let panel = document.getElementById('duanju-panel');
        if (panel) { panelUserClosed = false; return panel; }
        panel = document.createElement('div');
        panel.id = 'duanju-panel';
        panel.style.cssText = `position:fixed;top:12px;right:12px;z-index:2147483646;width:780px;max-width:94vw;max-height:90vh;overflow:auto;background:#18181b;color:#e4e4e7;font:12px/1.55 ui-monospace,Menlo,monospace;padding:14px;border-radius:10px;box-shadow:0 12px 48px rgba(0,0,0,0.75);border:1px solid #3f3f46;`;
        panel.innerHTML = `
            <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">
                <b style="color:#fff;font-size:13px;">⚡ 野果短剧 · Fluent-M3U8 三字段</b>
                <button id="duanju-close" style="padding:3px 10px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:4px;">✕</button>
            </div>
            <div style="margin-bottom:10px;display:flex;align-items:center;flex-wrap:wrap;gap:8px;">
                <button id="duanju-start" style="padding:8px 18px;cursor:pointer;background:#2563eb;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🚀 开始爬取</button>
                <button id="duanju-current" style="padding:8px 18px;cursor:pointer;background:#7c3aed;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🎬 抓取当前页</button>
                <button id="duanju-stop" style="padding:8px 12px;cursor:pointer;background:#dc2626;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;display:none;">⏹ 停止</button>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-referer" type="checkbox" ${CONFIG.EMBED_REFERER ? 'checked' : ''}> Referer</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cdnauth" type="checkbox" ${CONFIG.EMBED_CDN_AUTH ? 'checked' : ''}> x-cdn-auth</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-ua" type="checkbox" ${CONFIG.EMBED_USER_AGENT ? 'checked' : ''}> UA</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cookie" type="checkbox" ${CONFIG.EMBED_COOKIE ? 'checked' : ''}> Cookie</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-origin" type="checkbox" ${CONFIG.EMBED_ORIGIN ? 'checked' : ''}> Origin</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-auto-close-popup" type="checkbox" ${CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP ? 'checked' : ''}> 自动关闭“${CONFIG.DOWNLOAD_POPUP_TEXT}”</label>
                <span id="duanju-start-hint" style="color:#71717a;font-size:11px;flex-basis:100%;">就绪，等待开始</span>
            </div>
            <div style="margin-bottom:10px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
                <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;flex:1;min-width:280px;">保存目录:
                    <input id="duanju-savedir" type="text" value="${CONFIG.SAVE_DIR}" style="flex:1;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:4px 8px;font:inherit;">
                </label>
                <label style="color:#a1a1aa;font-size:11px;">M3U8 格式:
                    <select id="duanju-m3u8-format" style="background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:3px 6px;font:inherit;">
                        <option value="fluent" ${CONFIG.M3U8_TXT_FORMAT === 'fluent' ? 'selected' : ''}>Fluent-M3U8</option>
                        <option value="n-m3u8dl-re" ${CONFIG.M3U8_TXT_FORMAT === 'n-m3u8dl-re' ? 'selected' : ''}>N_m3u8DL-RE</option>
                        <option value="url-only" ${CONFIG.M3U8_TXT_FORMAT === 'url-only' ? 'selected' : ''}>仅 URL</option>
                    </select>
                </label>
            </div>
            <div style="display:flex;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">
                <button id="duanju-copy-m3u8" style="padding:6px 16px;cursor:pointer;background:#0891b2;color:#fff;border:none;border-radius:5px;font-weight:bold;font-size:12px;">📋 复制 m3u8</button>
                <button id="duanju-preview" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">预览</button>
                <button id="duanju-log-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📜 日志</button>
                <button id="duanju-debug-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#a1a1aa;border:none;border-radius:5px;">🐛 Debug: OFF</button>
                <button id="duanju-status-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📊 状态</button>
            </div>
            <div id="duanju-aux-bar" style="display:none;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">
                <button id="duanju-log-copy" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📋 复制日志</button>
                <button id="duanju-log-download" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">💾 下载</button>
                <button id="duanju-log-clear" style="padding:5px 12px;cursor:pointer;background:#7f1d1d;color:#e4e4e7;border:none;border-radius:5px;">🗑 清空日志</button>
                <label style="color:#a1a1aa;font-size:11px;cursor:pointer;"><input id="duanju-autoscroll" type="checkbox" checked> 自动滚动</label>
                <span id="duanju-log-count" style="color:#71717a;font-size:11px;align-self:center;"></span>
            </div>
            <div id="duanju-status" style="color:#a1a1aa;margin-bottom:6px;">就绪，等待开始</div>
            <div id="duanju-progress" style="display:none;margin-bottom:10px;">
                <div style="height:6px;background:#27272a;border-radius:3px;overflow:hidden;">
                    <div id="duanju-progress-bar" style="height:100%;width:0%;background:linear-gradient(90deg,#2563eb,#16a34a);transition:width 0.15s;"></div>
                </div>
            </div>
            <div id="duanju-summary" style="margin-bottom:10px;color:#a1a1aa;"></div>
            <div id="duanju-list"></div>
            <pre id="duanju-preview-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:300px;overflow:auto;color:#4ade80;font-size:11px;white-space:pre-wrap;word-break:break-all;"></pre>
            <pre id="duanju-log-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:360px;overflow:auto;font-size:11px;white-space:pre-wrap;word-break:break-all;line-height:1.5;"></pre>
            <pre id="duanju-status-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:280px;overflow:auto;color:#67e8f9;font-size:11px;white-space:pre-wrap;word-break:break-all;line-height:1.5;"></pre>
        `;
        document.body.appendChild(panel);
        bindListContextMenu(panel.querySelector('#duanju-list'));
        // ★ 统一为黄果格式：固定 Fluent 三字段，隐藏格式切换
        CONFIG.M3U8_TXT_FORMAT = 'fluent';
        try {
            const fmtSel = panel.querySelector('#duanju-m3u8-format');
            if (fmtSel) {
                const fmtLabel = fmtSel.closest('label');
                if (fmtLabel) fmtLabel.style.display = 'none';
                else fmtSel.style.display = 'none';
            }
        } catch (e) {}
        hideProgress();

        panel.querySelector('#duanju-close').onclick = () => { panelUserClosed = true; panel.remove(); };
        panel.querySelector('#duanju-start').onclick = () => startCrawl();
        panel.querySelector('#duanju-stop').onclick = () => {
            state.shouldStop = true;
            CrawlLog.warn('用户请求停止');
            setStatus('⏹ 已请求停止，等待当前集完成...');
        };
        panel.querySelector('#duanju-current').onclick = () => {
            setTimeout(() => { try { crawlCurrentPageOnly(); } catch (e) { setStatus('❌ ' + e.message); } }, 0);
        };
        panel.querySelector('#duanju-referer').onchange = (e) => { CONFIG.EMBED_REFERER = e.target.checked; };
        panel.querySelector('#duanju-ua').onchange = (e) => { CONFIG.EMBED_USER_AGENT = e.target.checked; };
        panel.querySelector('#duanju-cookie').onchange = (e) => { CONFIG.EMBED_COOKIE = e.target.checked; };
        panel.querySelector('#duanju-origin').onchange = (e) => { CONFIG.EMBED_ORIGIN = e.target.checked;
        panel.querySelector('#duanju-cdnauth').onchange = (e) => { CONFIG.EMBED_CDN_AUTH = e.target.checked; }; };
        panel.querySelector('#duanju-auto-close-popup').onchange = (e) => {
            CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP = e.target.checked;
            CrawlLog.info(`自动关闭“${CONFIG.DOWNLOAD_POPUP_TEXT}”${e.target.checked ? '已开启' : '已关闭'}`);
        };
        panel.querySelector('#duanju-savedir').oninput = (e) => { CONFIG.SAVE_DIR = e.target.value.trim(); };
        panel.querySelector('#duanju-m3u8-format').onchange = (e) => {
            CONFIG.M3U8_TXT_FORMAT = e.target.value;
            setStatus('✅ 格式已切换: ' + CONFIG.M3U8_TXT_FORMAT);
        };
        panel.querySelector('#duanju-copy-m3u8').onclick = () => {
            const results = getCachedResults();
            if (!results.length) { alert('还没有爬取结果'); return; }
            const entries = generateM3u8Entries(results);
            if (!entries.length) { alert('没有可导出的 m3u8 地址'); return; }
            copyToClipboard(buildM3u8TxtContent(entries)).then(() => setStatus('✅ 已复制'));
        };
        panel.querySelector('#duanju-preview').onclick = () => {
            const box = panel.querySelector('#duanju-preview-box');
            if (box.style.display === 'block') { box.style.display = 'none'; return; }
            const results = getCachedResults();
            const m3u8Name = buildTxtFilename(results, CONFIG.M3U8_OUTPUT_SUFFIX);
            const m3u8Content = buildM3u8TxtContent(generateM3u8Entries(results));
            box.textContent = `[保存目录] ${CONFIG.SAVE_DIR}\n[M3U8 格式] ${CONFIG.M3U8_TXT_FORMAT}\n\n━━━ ${m3u8Name} ━━━\n\n` + (m3u8Content || '(空)');
            box.style.display = 'block';
        };

        const auxBar = panel.querySelector('#duanju-aux-bar');
        const logBox = panel.querySelector('#duanju-log-box');
        const statusBox = panel.querySelector('#duanju-status-box');
        const logToggle = panel.querySelector('#duanju-log-toggle');
        const debugToggle = panel.querySelector('#duanju-debug-toggle');
        const statusToggle = panel.querySelector('#duanju-status-toggle');

        function refreshAuxBarVisibility() {
            const showAux = logBox.style.display === 'block' || statusBox.style.display === 'block';
            auxBar.style.display = showAux ? 'flex' : 'none';
        }

        logToggle.onclick = () => {
            const show = logBox.style.display !== 'block';
            logBox.style.display = show ? 'block' : 'none';
            logToggle.style.background = show ? '#1e3a8a' : '#3f3f46';
            refreshAuxBarVisibility();
            if (show) { renderLogBox(); updateLogStatsLabel(); }
        };
        debugToggle.onclick = () => {
            const on = !CrawlLog.debugEnabled;
            CrawlLog.setDebug(on);
            debugToggle.textContent = `🐛 Debug: ${on ? 'ON' : 'OFF'}`;
            debugToggle.style.color = on ? '#4ade80' : '#a1a1aa';
            debugToggle.style.background = on ? '#14532d' : '#3f3f46';
        };
        statusToggle.onclick = () => {
            const show = statusBox.style.display !== 'block';
            statusBox.style.display = show ? 'block' : 'none';
            statusToggle.style.background = show ? '#1e3a8a' : '#3f3f46';
            refreshAuxBarVisibility();
            if (show) { renderStatusBox(); startStatusTimer(); }
        };

        panel.querySelector('#duanju-log-copy').onclick = () => {
            const text = CrawlLog.toText();
            if (!text) { alert('暂无日志'); return; }
            copyToClipboard(text).then(() => {
                CrawlLog.info('日志已复制到剪贴板');
                setStatus('✅ 日志已复制');
            });
        };
        panel.querySelector('#duanju-log-download').onclick = () => {
            const text = CrawlLog.toText();
            if (!text) { alert('暂无日志'); return; }
            const blob = new Blob([text], { type: 'text/plain;charset=utf-8' });
            const url = URL.createObjectURL(blob);
            const d = new Date();
            const p = n => String(n).padStart(2, '0');
            const fname = `yeguo_log_${d.getFullYear()}${p(d.getMonth()+1)}${p(d.getDate())}_${p(d.getHours())}${p(d.getMinutes())}${p(d.getSeconds())}.txt`;
            const a = document.createElement('a');
            a.href = url; a.download = fname;
            document.body.appendChild(a); a.click();
            setTimeout(() => { URL.revokeObjectURL(url); a.remove(); }, 1000);
            CrawlLog.info(`日志已下载：${fname}`);
        };
        panel.querySelector('#duanju-log-clear').onclick = () => {
            if (!confirm('确定清空所有日志？此操作不可恢复。')) return;
            const n = CrawlLog.count();
            CrawlLog.clear();
            CrawlLog.info(`已清空 ${n} 条日志`);
            setStatus('🗑 日志已清空');
        };
        const autoScrollChk = panel.querySelector('#duanju-autoscroll');
        autoScrollChk.checked = CrawlLog.autoScroll;
        autoScrollChk.onchange = (e) => {
            CrawlLog.setAutoScroll(e.target.checked);
        };

        return panel;
    }

    function setStatus(text) { const s = document.getElementById('duanju-status'); if (s) s.textContent = text; }
    function setProgress(done, total) {
        const wrap = document.getElementById('duanju-progress');
        const bar = document.getElementById('duanju-progress-bar');
        if (!wrap || !bar) return;
        wrap.style.display = 'block';
        bar.style.width = (total > 0 ? Math.round(done * 100 / total) : 0) + '%';
    }
    function hideProgress() { const w = document.getElementById('duanju-progress'); if (w) w.style.display = 'none'; }
    function setStartButtonState(running) {
        const btn = document.getElementById('duanju-start');
        const cur = document.getElementById('duanju-current');
        const stp = document.getElementById('duanju-stop');
        const hint = document.getElementById('duanju-start-hint');
        if (!btn) return;
        if (running) {
            btn.disabled = true; btn.textContent = '⏳ 爬取中...'; btn.style.background = '#525252';
            if (cur) { cur.disabled = true; cur.style.opacity = '0.5'; }
            if (stp) stp.style.display = 'inline-block';
            if (hint) hint.textContent = '自动切换集数中，页面会跟随刷新，请勿手动操作';
        } else {
            btn.disabled = false; btn.textContent = '🚀 开始爬取'; btn.style.background = '#2563eb';
            if (cur) { cur.disabled = false; cur.style.opacity = '1'; }
            if (stp) stp.style.display = 'none';
            if (hint) hint.textContent = '点击按钮开始扫描当前列表页';
            hideProgress();
        }
    }

    // ==================== 条目/文件名/内容 ====================
    function deriveDramaTitle(results) {
        const titles = results.map(r => (r.baseTitle || '').trim()).filter(Boolean);
        if (!titles.length) return '野果短剧';
        let common = titles[0];
        for (let i = 1; i < titles.length; i++) {
            let j = 0;
            while (j < common.length && j < titles[i].length && common[j] === titles[i][j]) j++;
            common = common.slice(0, j).trim();
            if (!common) break;
        }
        common = common.replace(/[\s\-_·,，。.、:：]+$/, '');
        if (common && common.length >= 2) return common;
        return titles[0];
    }
    function buildTxtFilename(results, suffix = '') {
        const drama = sanitizeFilename(deriveDramaTitle(results));
        return drama + (suffix || '') + CONFIG.OUTPUT_EXT;
    }
    function composeName(entry) {
        const base = entry.baseTitle || '';
        const seqName = `第${pad(entry.seq)}集`;
        const epPart = entry.original || seqName;
        return base ? `${base} ${epPart}` : epPart;
    }
    function generateM3u8Entries(results) {
        const entries = [];
        for (const r of results) {
            const urls = (r.videos || []).filter(isM3u8Url);
            if (!urls.length) continue;
            const pageReferer = r.url || location.href;
            const { start = 0, end = 0 } = r.epInfo || {};
            const hasRange = start > 0 && end >= start;
            const sameEp = hasRange && start === end;
            const baseTitle = r.baseTitle || '';
            for (let i = 0; i < urls.length; i++) {
                let ep = 0, qSuffix = '';
                if (sameEp && urls.length > 1) {
                    ep = start;
                    qSuffix = detectQuality(urls[i], i);
                    if (qSuffix) qSuffix = '_' + qSuffix;
                } else if (hasRange) {
                    ep = start + i;
                }
                const original = ep > 0 ? `第${pad(ep)}集${qSuffix}` : '';
                const entry = { url: urls[i], seq: ep > 0 ? ep : (i + 1), original, baseTitle, referer: pageReferer, name: '' };
                entry.name = composeName(entry);
                entries.push(entry);
            }
        }
        return entries;
    }
    function buildM3u8TxtContent(entries) {
        const saveDir = CONFIG.SAVE_DIR ? CONFIG.SAVE_DIR.replace(/\\/g, '/') : '';
        const fallbackReferer = location.href;
        return entries.map(e => {
            const name = e.name || 'video';
            const referer = e.referer || fallbackReferer;
            switch (CONFIG.M3U8_TXT_FORMAT) {
                case 'n-m3u8dl-re': {
                    const parts = [e.url];
                    parts.push(`--save-name "${escapeCmdArg(name)}"`);
                    if (saveDir) parts.push(`--save-dir "${escapeCmdArg(saveDir)}"`);
                    if (CONFIG.EMBED_REFERER) parts.push(`--referer "${escapeCmdArg(referer)}"`);
                    if (CONFIG.EMBED_USER_AGENT) parts.push(`-H "User-Agent: ${escapeCmdArg(CONFIG.USER_AGENT)}"`);
                    if (CONFIG.EMBED_COOKIE) { const ck = getCurrentCookies(); if (ck) parts.push(`-H "Cookie: ${escapeCmdArg(ck)}"`); }
                    if (CONFIG.EMBED_ORIGIN) parts.push(`-H "Origin: ${escapeCmdArg(getCurrentOrigin())}"`);
                    return parts.join(' ');
                }
                case 'url-only': return e.url;
                default: return buildM3u8Line(name, e.url, referer);
            }
        }).join('\n');
    }

    // ==================== 渲染 ====================
    function renderResults(results) {
        let list = document.getElementById('duanju-list');
        if (!list) {
            // 面板被页面重渲染冲掉、或用户点过 ✕：原来这里直接 return，
            // 整轮爬取就一条都不显示，非得再点一次「开始」（开头会 ensurePanel）才冒出来。
            if (!panelUserClosed) { try { ensurePanel(); } catch (e) {} }
            list = document.getElementById('duanju-list');
            if (!list) return;
        }
        const summary = document.getElementById('duanju-summary');
        // 先把 URL 列表要用的东西算好；这一步失败也绝不能连累下面的列表渲染
        const nameMap = new Map();
        let m3u8Filename = '—';
        let entryCount = 0;
        try {
            const entries = generateM3u8Entries(results);
            entryCount = entries.length;
            entries.forEach(e => nameMap.set(e.url, e));
            m3u8Filename = results.length ? buildTxtFilename(results, CONFIG.M3U8_OUTPUT_SUFFIX) : '—';
        } catch (e) {
            try { console.error('[renderResults] 条目生成失败:', e); } catch (_) {}
        }

        let html = '';
        results.forEach((r, i) => {
            html += `<div style="margin-bottom:12px;padding-bottom:10px;border-bottom:1px solid #27272a;">`;
            const urls = (r.videos || []).filter(isM3u8Url);
            const names = urls.map(u => nameMap.get(u)?.name || '').filter(Boolean);
            const displayName = names[0] || r.title;
            const okMark = urls.length ? '✅' : '⏳';
            html += `<div style="color:#fbbf24;font-weight:bold;">${okMark} [${i + 1}] ${escapeHtml(displayName)}</div>`;
            const renderRow = (v) => {
                const entry = nameMap.get(v);
                const nm = entry ? entry.name + '.ts' : 'video.ts';
                const referer = (entry && entry.referer) || r.url || location.href;
                return `<div class="duanju-video-row" data-video-url="${escapeHtml(v)}" data-video-name="${escapeHtml(entry ? entry.name : 'video')}" data-video-referer="${escapeHtml(referer)}" style="margin-left:6px;word-break:break-all;cursor:context-menu;padding:2px 4px;">
                    <span style="color:#22d3ee;font-weight:bold;">${escapeHtml(nm)}</span>
                    <div style="color:#4ade80;margin-left:6px;">${escapeHtml(v)}</div>
                </div>`;
            };
            if (urls.length) urls.forEach(v => { html += renderRow(v); });
            else html += `<div style="color:#71717a;margin-left:6px;font-size:11px;">等待抓取…</div>`;
            html += `</div>`;
        });
        list.innerHTML = html;

        try {
            const m3u8Count = results.filter(r => (r.videos || []).some(isM3u8Url))
                .reduce((s, r) => s + (r.videos || []).filter(isM3u8Url).length, 0);
            const doneEps = results.filter(r => (r.videos || []).some(isM3u8Url)).length;
            if (summary) summary.innerHTML = `
            <span style="color:#4ade80;">✓ ${doneEps}/${results.length}</span> 集抓到 ·
            <span style="color:#22d3ee;">${m3u8Count}</span> 条<br>
            <span style="color:#e4e4e7;">📄 文件名: </span><span style="color:#22d3ee;">${escapeHtml(m3u8Filename)}</span>
            <span style="color:#71717a;">(${entryCount} 行 · ${escapeHtml(CONFIG.M3U8_TXT_FORMAT)})</span>
        `;
        } catch (e) {
            try { console.error('[renderResults] 汇总失败:', e); } catch (_) {}
        }
        persistResults(results, false);
        try { updateLogStatsLabel(); } catch (e) {}
    }

    // 开跑前先铺一层骨架：让用户一眼看到「共 N 集」的列表已就位，
    // 而不是清空后对着半截空面板等第一集跑完。
    function renderSkeleton(eps, dramaTitle) {
        let list = document.getElementById('duanju-list');
        if (!list) {
            if (!panelUserClosed) { try { ensurePanel(); } catch (e) {} }
            list = document.getElementById('duanju-list');
            if (!list) return;
        }
        let html = '';
        for (const ep of eps) {
            html += `<div style="margin-bottom:12px;padding-bottom:10px;border-bottom:1px solid #27272a;">
                <div style="color:#fbbf24;font-weight:bold;">⏳ 第${escapeHtml(String(ep))}集</div>
                <div style="color:#71717a;margin-left:6px;font-size:11px;">等待抓取…</div>
            </div>`;
        }
        list.innerHTML = html;
        const summary = document.getElementById('duanju-summary');
        if (summary) summary.innerHTML = `<span style="color:#a1a1aa;">${escapeHtml(dramaTitle || '')} · 共 ${eps.length} 集 · 正在逐集抓取</span>`;
    }

    let _lastCaughtSig = -1;
    function updateProgress(done, total, resultsMap, tStart) {
        setProgress(done, total);
        // 只要「已抓到的集数」比上次多了就立刻渲染一次：新链接必须马上可见，
        // 不能等 done%3 的那个节流点（前两集常常就是这么被憋掉的）
        const caught = TRACKER.byEp.size;
        const grew = caught !== _lastCaughtSig;
        if (grew) _lastCaughtSig = caught;
        const shouldRender = grew || (done % CONFIG.RENDER_EVERY_N === 0) || (done > total - 3);
        let m3u8n = 0;
        if (shouldRender) {
            const currentResults = Array.from(resultsMap.values()).map(r => {
                const set = TRACKER.byEp.get(r.epInfo.start);
                return { ...r, videos: set ? Array.from(set) : [] };
            });
            m3u8n = currentResults.reduce((s, r) => s + r.videos.length, 0);
            scheduleRender(currentResults);
        } else {
            for (const r of resultsMap.values()) {
                const set = TRACKER.byEp.get(r.epInfo.start);
                if (set) m3u8n += set.size;
            }
        }
        const elapsed = ((performance.now() - tStart) / 1000).toFixed(1);
        const avg = done > 0 ? (elapsed / done).toFixed(2) : '0';
        setStatus(`⚡ ${done}/${total} · M3U8=${m3u8n} · ${elapsed}s (${avg}s/集)`);
    }

    // ==================== 主流程 ====================
    /* 对外入口：实现体改名 startCrawlImpl，异常由这里兜住 —— 主流程任何一步抛出来
       都不能把 isRunning 留在 true，否则按钮永久变灰、只能刷页面才能再点。 */
    function startCrawl() {
        return Promise.resolve().then(startCrawlImpl).catch(err => {
            try { console.error('[startCrawl] 中断:', err); } catch (e) {}
            isRunning = false;
            try { if (typeof state !== 'undefined') state.shouldStop = false; } catch (e) {}
            try { setStartButtonState(false); } catch (e) {}
            try { setStatus('❌ 爬取中断：' + ((err && err.message) || err) + '（可重试）'); } catch (e) {}
        });
    }

    async function startCrawlImpl() {
        if (isRunning) return;
        // ★ 立刻占位。extractAllEpisodeNumbers 里有 await，原来 isRunning 是在它之后才置 true，
        // 这中间再点一次「开始」会并发出第二个循环：两个循环各清一次列表、各写各的结果，
        // 表现就是第一次点下去像是白跑一趟，第二次点才把缓存里的东西一次性刷出来。
        isRunning = true;
        ensurePanel();
        panelUserClosed = false;
        setStartButtonState(true);
        // 上一轮收尾时的「暂停收集」可能还挂着 2.5 秒的延时复位，这里直接清掉
        TRACKER.paused = false;

        let dramaId = getCurrentDramaId();
        if (!dramaId) {
            CrawlLog.error('当前页面不是剧集页，无法开始');
            setStatus('❌ 当前页面不是剧集页');
            isRunning = false; setStartButtonState(false);
            return;
        }
        // 详情页 URL 里可能还挂着「上一部剧」的 ID（实测出现过 URL=4423 / 选集=3935），
        // 选集容器里的才是本页真正要爬的那部，不一致时以选集为准
        const gridId = getDramaIdFromEpisodeLinks();
        if (gridId && gridId !== dramaId) {
            CrawlLog.warn(`页面剧 ID=${dramaId} 与选集剧 ID=${gridId} 不一致，按选集为准`);
            dramaId = gridId;
        }

        CrawlLog.info('══════════════════════════════════════');
        CrawlLog.info(`🚀 开始爬取 | URL=${location.href}`);
        if (!CrawlLog.debugEnabled) {
            CrawlLog.info('提示：点击「🐛 Debug」可查看详细步骤日志');
        }

        setStatus('正在采集全部集数...');
        const eps = await extractAllEpisodeNumbers();
        if (!eps.length) {
            CrawlLog.error('未找到剧集列表');
            setStatus('❌ 未找到剧集列表');
            isRunning = false; setStartButtonState(false);
            return;
        }

        const dramaTitle = extractDramaTitle() || ('短剧' + dramaId);
        const originalEp = getCurrentEpisode();

        state.shouldStop = false;
        CrawlLog.info(`📖 剧名=${dramaTitle} | ID=${dramaId} | 总集数=${eps.length} | 起始集=${originalEp}`);

        if (TRACKER.dramaId !== dramaId) {
            CrawlLog.info(`切换剧集 ${TRACKER.dramaId || '(空)'} → ${dramaId}，清空收集器`);
            TRACKER.byEp.clear();
            TRACKER.dramaId = dramaId;
        } else {
            CrawlLog.debug(`保留已有 m3u8 数据（同剧集 ${dramaId}，共 ${TRACKER.byEp.size} 集已缓存）`);
        }

        // 详情页没有播放器，也就不会有任何 m3u8 请求；先落到第一集的播放地址，
        // 否则整个循环会在第一集上白白等超时。落位本身会新建播放器，故第一集不必再 force 绕行
        let landedFromDetail = false;
        if (!isPlayPage()) {
            const firstPath = buildEpisodePath(dramaId, eps[0]);
            CrawlLog.info(`当前不是播放页，先切到第 ${eps[0]} 集播放地址`);
            forceNavigate(firstPath);
            if (await waitForUrlPath(firstPath, CONFIG.NAV_VERIFY_TIMEOUT_MS)) {
                await sleep(CONFIG.NAV_SETTLE_MS);
                // 光 URL 变过来不算数，得看播放器有没有真的挂上：挂上了说明路由确实重建了播放器，
                // 第一集不必再绕行；没挂上就交回 force 分支去逼一次
                const dl = Date.now() + 1500;
                while (Date.now() < dl && !document.querySelector('.dplayer')) await sleep(80);
                landedFromDetail = !!document.querySelector('.dplayer');
                if (!landedFromDetail) CrawlLog.warn('已切到播放页但播放器未挂载，第 1 集将绕行重建');
            } else {
                CrawlLog.warn('切到播放页失败，将按常规导航继续');
            }
        }

        const list = document.getElementById('duanju-list');
        if (list) list.innerHTML = '';
        const summary = document.getElementById('duanju-summary');
        if (summary) summary.innerHTML = '';
        const previewBox = document.getElementById('duanju-preview-box');
        if (previewBox) { previewBox.style.display = 'none'; previewBox.textContent = ''; }

        setProgress(0, eps.length);
        const tStart = performance.now();

        const resultsMap = new Map();
        eps.forEach(ep => {
            resultsMap.set(ep, {
                url: buildEpisodeUrl(dramaId, ep),
                title: `第${ep}集`,
                dateText: '', timestamp: ep,
                epInfo: { start: ep, end: ep },
                baseTitle: dramaTitle,
                videos: [],
            });
        });

        // ★ 先铺骨架再开跑 + 接上「抓到即渲染」：
        // 原来清空列表后什么都不画，第一屏是空白；抓到第一条也不刷新（节流点在第 3 集），
        // 用户盯着十几秒空面板，自然以为「第一次点没反应」。
        _liveResultsMap = resultsMap;
        _lastCaughtSig = -1;
        renderSkeleton(eps, dramaTitle);

        let navFailCount = 0;
        let epTimeoutCount = 0;
        let epOkCount = 0;

        for (let i = 0; i < eps.length; i++) {
            const ep = eps[i];
            if (state.shouldStop) {
                CrawlLog.warn(`用户中断，停止于第 ${ep} 集`);
                break;
            }
            const tEp = performance.now();
            CrawlLog.debug(`── [${i + 1}/${eps.length}] 第${pad(ep)}集 开始处理`);

            const existing = TRACKER.byEp.get(ep);
            if (existing && existing.size > 0) {
                CrawlLog.info(`第${pad(ep)}集 已有 m3u8 (${existing.size} 个)，跳过导航`);
                epOkCount++;
                updateProgress(i + 1, eps.length, resultsMap, tStart);
                continue;
            }

            // 当前 URL 已经是本集时，播放器不会为同一个地址重新请求 m3u8，
            // 必须让它绕一圈重建播放器（典型场景：用户就停在第 1 集上点开始爬）。
            // 例外：刚从详情页落位过来的第一集，播放器本来就是新建的，不必再绕
            const needForce = currentEpFromUrl() === ep && !(landedFromDetail && ep === eps[0]);
            state.currentCrawlEp = ep;
            const navigated = await navigateToEpisode(dramaId, ep, needForce);

            if (!navigated) {
                navFailCount++;
                CrawlLog.warn(`第${pad(ep)}集 导航失败，跳过本集`);
                state.currentCrawlEp = 0;
                updateProgress(i + 1, eps.length, resultsMap, tStart);
                continue;
            }

            const isAdEp = CONFIG.AD_CLEAN_EPISODES.includes(ep);
            const timeout = isAdEp ? CONFIG.EPISODE_WAIT_AD_MS : CONFIG.EPISODE_WAIT_MS;
            CrawlLog.debug(`第${pad(ep)}集 等待 m3u8（timeout=${timeout}ms, 广告集=${isAdEp}）`);
            const got = await waitForEpisodeM3u8(ep, timeout);

            state.currentCrawlEp = 0;

            const dt = ((performance.now() - tEp) / 1000).toFixed(2);
            if (got) {
                const cnt = (TRACKER.byEp.get(ep) || new Set()).size;
                CrawlLog.ok(`第${pad(ep)}集 ✅ 抓到 ${cnt} 个 m3u8 (用时 ${dt}s)`);
                epOkCount++;
            } else {
                CrawlLog.warn(`第${pad(ep)}集 ⚠️ 等待 m3u8 超时 ${dt}s（可能是广告集或加载慢）`);
                epTimeoutCount++;
            }
            updateProgress(i + 1, eps.length, resultsMap, tStart);
        }

        const finalResults = Array.from(resultsMap.values()).map(r => {
            const set = TRACKER.byEp.get(r.epInfo.start);
            return { ...r, videos: set ? Array.from(set) : [] };
        });

        renderResults(finalResults);
        persistResults(finalResults, true);
        GM_setValue('2048ai_last_result', JSON.stringify(finalResults));

        if (CONFIG.RESTORE_ORIGINAL_EP && !state.shouldStop && originalEp) {
            // 回原集只为把播放器还给用户，期间抓到的流不属于任何目标集：
            // 不暂停的话，智能电视式的「切集残留」会把上一集的地址记到原集头上
            TRACKER.paused = true;
            try {
                state.currentCrawlEp = 0;
                CrawlLog.info(`↩ 返回原集第 ${originalEp} 集`);
                await navigateToEpisode(dramaId, originalEp);
            } finally {
                setTimeout(() => { TRACKER.paused = false; }, 2500);
            }
        }
        state.currentCrawlEp = 0;

        const m3u8n = finalResults.reduce((s, r) => s + r.videos.length, 0);
        const emptyEps = finalResults.filter(r => r.videos.length === 0).map(r => r.epInfo.start);
        const elapsed = ((performance.now() - tStart) / 1000).toFixed(1);
        const avg = (elapsed / eps.length).toFixed(2);

        CrawlLog.info('──────────────────────────────────────');
        CrawlLog.info(`📊 汇总: 成功 ${epOkCount} 集 / 超时 ${epTimeoutCount} 集 / 导航失败 ${navFailCount} 集`);
        CrawlLog.info(`📊 m3u8 总数=${m3u8n} | 用时 ${elapsed}s (${avg}s/集)`);
        if (emptyEps.length) CrawlLog.warn(`⚠️ 未捕获集数: ${emptyEps.join(', ')}`);
        CrawlLog.info('══════════════════════════════════════');

        let statusMsg;
        if (state.shouldStop) {
            statusMsg = `⏹ 已停止 · ${finalResults.length - emptyEps.length}/${finalResults.length} 集 · M3U8=${m3u8n} · ${elapsed}s`;
        } else {
            statusMsg = `✅ 完成 · ${finalResults.length - emptyEps.length}/${finalResults.length} 集 · M3U8=${m3u8n} · 用时 ${elapsed}s (${avg}s/集)`;
            if (emptyEps.length) statusMsg += ` · 未捕获: ${emptyEps.join(',')}`;
        }
        setStatus(statusMsg);

        _liveResultsMap = null;
        _lastCaughtSig = -1;
        isRunning = false;
        setStartButtonState(false);
        state.shouldStop = false;
    }

    function crawlCurrentPageOnly() {
        ensurePanel();
        const info = parseEpisodeInfo(location.pathname);
        if (!info) { alert('当前页面不是剧集页'); return; }
        trackerCheckDrama();
        const ep = info.episode;
        const dramaId = info.dramaId;
        const set = TRACKER.byEp.get(ep);
        const videos = set ? Array.from(set) : [];
        const result = {
            url: location.href,
            title: `第${ep}集`,
            dateText: '', timestamp: ep,
            epInfo: { start: ep, end: ep },
            baseTitle: extractDramaTitle() || ('短剧' + dramaId),
            videos,
        };
        renderResults([result]);
        persistResults([result], true);
        if (!videos.length) {
            CrawlLog.warn(`抓取当前页 · 第${ep}集 暂无 m3u8`);
            setStatus(`⚠️ 第${ep}集暂无 m3u8，请等待视频加载或手动点一下集数按钮`);
        } else {
            CrawlLog.ok(`抓取当前页 · 第${ep}集 · ${videos.length} 个 m3u8`);
            setStatus(`✅ 第${ep}集 · ${videos.length} 个 m3u8`);
        }
    }

    // ==================== 初始化 ====================
    function init() {
        CrawlLog.load();
        ensurePanel();
        startPopupAdWatcher();
        CrawlLog.info(`野果短剧爬取器 v${SCRIPT_VERSION} 已加载 · 自动关闭“${CONFIG.DOWNLOAD_POPUP_TEXT}”：${CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP ? '开启' : '关闭'}`);
        setStatus('就绪，等待开始');
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }

    // 菜单命令
    try {
        GM_registerMenuCommand('📊 打开面板', () => ensurePanel());
        GM_registerMenuCommand('🐛 切换 Debug', () => {
            CrawlLog.setDebug(!CrawlLog.debugEnabled);
            CrawlLog.info(`Debug 模式：${CrawlLog.debugEnabled ? '开启' : '关闭'}`);
        });
        GM_registerMenuCommand('🔘 切换自动关闭下载弹窗', () => {
            CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP = !CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP;
            CrawlLog.info(`自动关闭“${CONFIG.DOWNLOAD_POPUP_TEXT}”：${CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP ? '开启' : '关闭'}`);
            // 同步面板复选框
            const chk = document.getElementById('duanju-auto-close-popup');
            if (chk) chk.checked = CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP;
        });
    } catch (e) {}
})(),/(?:^|\.)youzidj\.com$/.test(e)&&0===t.indexOf("/dramas/")&&function(){const e="v1.0",t=new Map,n=new Set,o=function(){try{return window.top!==window.self}catch(e){return!0}}();
function r(){const e=location.pathname.match(/\/dramas\/([^\/]+)\/season-(\d+)\/episode-(\d+)\/?/);return e?{slug:e[1],season:parseInt(e[2],10)||1,ep:parseInt(e[3],10)}:null}function a(e){if(!e||"string"!=typeof e)return!1;const t=String(e);return/\.m3u8(?:[?#]|$)/i.test(t)||/\/m3u8(?:\/|[?#]|$)/i.test(t)||/[?&](?:type|format)=m3u8/i.test(t)||/\/hls\//i.test(t)}function i(e){if(!e||"string"!=typeof e)return;if(!a(e))return;
let i;try{i=new URL(e,location.href).href}catch(t){i=e}if(n.has(i))return;const l=r();if(!l)return;n.add(i);const s=l.ep;if(t.has(s)||t.set(s,[]),t.get(s).push(i),console.log(`[柚子] 捕获 m3u8 · 第${s}集:`,i),o)try{window.parent.postMessage({type:"yo-m3u8",ep:s,url:i},"*")}catch(e){}else try{window.dispatchEvent(new CustomEvent("yo-m3u8",{detail:{ep:s,url:i}}))}catch(e){}}
function l(){try{if(!r())return;const e=document.querySelector("#player[data-video][data-version]");if(!e)return;const t=e.getAttribute("data-video"),n=e.getAttribute("data-version");if(t&&n){i(`${location.origin}/media/${t}/${n}/master.m3u8`)}}catch(e){}}function s(){try{if(!r())return;const e=document.querySelectorAll('script[type="application/ld+json"]');for(const t of e){const e=(t.textContent||"").trim();if(!e)continue;let n;try{n=JSON.parse(e)}catch(e){continue}const o=Array.isArray(n)?n:[n];for(const e of o){if(!e||"object"!=typeof e)continue;const t=e.contentUrl||e.associatedMedia&&e.associatedMedia.contentUrl;t&&a(t)&&i(t)}}}catch(e){}}function c(){try{const e=performance.getEntriesByType("resource");for(const t of e)t&&t.name&&a(t.name)&&i(t.name)}catch(e){}}try{new PerformanceObserver(e=>{for(const t of e.getEntries())t.name&&a(t.name)&&i(t.name)}).observe({entryTypes:["resource"]})}catch(e){}try{const e=XMLHttpRequest.prototype.open;XMLHttpRequest.prototype.open=function(t,n){try{n&&i(n)}catch(e){}return e.apply(this,arguments)}}catch(e){}try{const e=window.fetch;window.fetch=function(t){try{const e="string"==typeof t?t:t&&t.url;e&&i(e)}catch(e){}return e.apply(this,arguments)}}catch(e){}try{const e=MediaSource.prototype.addSourceBuffer;MediaSource.prototype.addSourceBuffer=function(t){const n=e.apply(this,arguments);try{setTimeout(c,500),setTimeout(c,1500);const e=n.appendBuffer;n.appendBuffer=function(t){return n.__yoMseTouched||(n.__yoMseTouched=!0,setTimeout(c,300)),e.apply(this,arguments)}}catch(e){}return n}}catch(e){}if(o)return void window.addEventListener("load",()=>{setTimeout(()=>{try{const e=document.querySelector("#start-playback, #toggle-play, .player-start, .player-center-transport button");e&&e.click()}catch(e){}},300),setTimeout(s,300),setTimeout(l,400),setTimeout(c,1e3),setTimeout(c,2500)});
const u={CONCURRENCY:3,IFRAME_TIMEOUT_MS:15e3,IFRAME_SETTLE_MS:800,PERFORMANCE_POLL_MS:600,M3U8_FIELDS:["name","url","full-request"],M3U8_FIELD_SEP:"#",M3U8_TXT_FORMAT:"fluent",OUTPUT_EXT:".txt",M3U8_OUTPUT_SUFFIX:"_m3u8",PAD_WIDTH:2,SAVE_DIR:"E:/Downloads",EMBED_REFERER:!0,EMBED_USER_AGENT:!0,USER_AGENT:navigator.userAgent||"Mozilla/5.0",EMBED_COOKIE:!0,EMBED_ORIGIN:!0,EMBED_CDN_AUTH:!1,EMBED_FINGERPRINT:!1,// 默认关闭，输出格式与其他站点一致（3 字段）
LOG_MAX_MEM:2e3,LOG_MAX_PERSIST:500},d=["sec-ch-ua","sec-ch-ua-mobile","sec-ch-ua-platform","sec-fetch-dest","sec-fetch-mode","sec-fetch-site","Accept-Language","Accept-Encoding"];
let p=null;
function g(e){const t=function(){if(p)return p;const e={};
try{const t=navigator.userAgentData;t&&Array.isArray(t.brands)&&t.brands.length&&(e["sec-ch-ua"]=t.brands.map(e=>`"${e.brand}";v="${e.version}"`).join(", "),e["sec-ch-ua-mobile"]=t.mobile?"?1":"?0",t.platform&&(e["sec-ch-ua-platform"]=`"${t.platform}"`))}catch(e){}if(!e["sec-ch-ua"]){const t=navigator.userAgent.match(/Chrome\/(\d+)/),n=t?t[1]:"124";e["sec-ch-ua"]=`"Not_A Brand";v="8", "Chromium";v="${n}", "Google Chrome";v="${n}"`}if(e["sec-ch-ua-mobile"]||(e["sec-ch-ua-mobile"]=/Mobile|Android/i.test(navigator.userAgent)?"?1":"?0"),!e["sec-ch-ua-platform"]){const t=navigator.userAgent;let n="Windows";/Macintosh|Mac OS X/i.test(t)?n="macOS":/Android/i.test(t)?n="Android":/Linux/i.test(t)&&!/Android/i.test(t)?n="Linux":/CrOS/i.test(t)?n="Chrome OS":/iPhone|iPad|iPod/i.test(t)&&(n="iOS"),e["sec-ch-ua-platform"]=`"${n}"`}e["sec-fetch-dest"]="empty",e["sec-fetch-mode"]="cors";
const t=navigator.language||"zh-CN",n=t.split("-")[0];return e["Accept-Language"]=`${t},${n};q=0.9,en;q=0.8`,
e["Accept-Encoding"]="gzip, deflate, br, zstd",p=e,e}(),n={};for(const e of d)"sec-fetch-site"!==e&&null!=t[e]&&(n[e]=t[e]);let o="cross-site";if(e)try{const t=new URL(e,location.href);t.host===location.host?o="same-origin":t.hostname!==location.hostname&&t.hostname.split(".").slice(-2).join(".")===location.hostname.split(".").slice(-2).join(".")&&(o="same-site")}catch(e){}n["sec-fetch-site"]=o;
const r={};for(const e of d)null!=n[e]&&(r[e]=n[e]);return r}
let f=!1,h=!1;const y={shouldStop:!1},m=e=>new Promise(t=>setTimeout(t,e));function b(e){return String(null==e?"":e).replace(/[&<>"']/g,e=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[e]))}function E(e){return String(null==e?"":e).replace(/"/g,'\\"')}function x(e){return String(e).padStart(u.PAD_WIDTH,"0")}function _(e){return a(e)}function v(e,t){if(!e)return"";const n=e.match(/(\d{3,4})[pP](?:\.m3u8|\?|\/|$)/);if(n)return n[1]+"p";const o=e.match(/[_\-/](1080|720|540|480|360)(?:[_\-/.]|$)/);return o?o[1]+"p":t>0?"v"+(t+1):""}function w(e){return navigator.clipboard?.writeText?navigator.clipboard.writeText(e):new Promise((t,n)=>{const o=document.createElement("textarea");o.value=e,o.style.cssText="position:fixed;top:-1000px;left:-1000px;opacity:0;",document.body.appendChild(o),o.select();try{document.execCommand("copy"),t()}catch(e){n(e)}document.body.removeChild(o)})}function $(){try{return document.cookie||""}catch{return""}}function S(){return location.origin}
function M(e,t){const n=[];let o=null;try{o=new URL(e||location.href,location.href)}catch(e){}n.push("GET "+(o?o.href:e||"")+" HTTP/1.1"),o&&n.push("Host: "+o.host),n.push("Referer: "+(t||location.href));try{n.push("User-Agent: "+(u.USER_AGENT||navigator.userAgent||""))}catch(e){}try{const e=document.cookie||"";e&&n.push("Cookie: "+e)}catch(e){}try{n.push("Origin: "+location.origin)}catch(e){}
try{{const t=g(e);for(const e in t)null!=t[e]&&""!==t[e]&&n.push(e+": "+t[e])}}catch(e){}
try{if("function"==typeof getCdnAuth){const e=getCdnAuth();e&&e.key&&e.value&&n.push(e.key+": "+e.value)}}catch(e){}return n.join("; ")}function T(e,t,n){const o={name:e||"video",url:t,referer:u.EMBED_REFERER?n||location.href:"",ua:u.EMBED_USER_AGENT?u.USER_AGENT:"",cookie:u.EMBED_COOKIE?$():"","full-request":M(t,n)};return[...u.M3U8_FIELDS].map(e=>null!=o[e]?String(o[e]):"").join(u.M3U8_FIELD_SEP||"#")}
const k={INFO:"#93c5fd",OK:"#4ade80",WARN:"#fbbf24",ERROR:"#f87171",DEBUG:"#a1a1aa"},R={entries:[],debugEnabled:!1,autoScroll:!0,_saveTimer:null,_fmt(e){const t=new Date(e),n=e=>String(e).padStart(2,"0");return`${t.getFullYear()}-${n(t.getMonth()+1)}-${n(t.getDate())} ${n(t.getHours())}:${n(t.getMinutes())}:${n(t.getSeconds())}`},add(e,t){if("DEBUG"===e&&!this.debugEnabled)return;const n={ts:Date.now(),level:e,msg:String(t)};this.entries.push(n),this.entries.length>u.LOG_MAX_MEM&&this.entries.splice(0,this.entries.length-u.LOG_MAX_MEM),console.log(`[柚子] [${String(e).padEnd(5)}] ${t}`),I(),this._scheduleSave()},info(e){this.add("INFO",e)},ok(e){this.add("OK",e)},warn(e){this.add("WARN",e)},error(e){this.add("ERROR",e)},debug(e){this.add("DEBUG",e)},setDebug(e){this.debugEnabled=!!e;try{GM_setValue("yo_debug",!!e)}catch(e){}this.add("INFO","Debug 模式已 "+(e?"开启":"关闭")),I()},setAutoScroll(e){this.autoScroll=!!e;try{GM_setValue("yo_autoscroll",!!e)}catch(e){}},_scheduleSave(){this._saveTimer||(this._saveTimer=setTimeout(()=>{this._saveTimer=null,this.save()},1500))},save(){try{GM_setValue("yo_logs",JSON.stringify(this.entries.slice(-u.LOG_MAX_PERSIST)))}catch(e){}},load(){try{const e=JSON.parse(GM_getValue("yo_logs","[]"));Array.isArray(e)&&(this.entries=e.filter(e=>e&&e.ts&&"string"==typeof e.msg))}catch(e){this.entries=[]}try{this.debugEnabled=!!GM_getValue("yo_debug",!1)}catch(e){}try{this.autoScroll=!1!==GM_getValue("yo_autoscroll",!0)}catch(e){}},clear(){this.entries=[];try{GM_setValue("yo_logs","[]")}catch(e){}I()},toText(){return this.entries.map(e=>`[${this._fmt(e.ts)}] [${String(e.level||"INFO").padEnd(5)}] ${e.msg}`).join("\n")},count(){return this.entries.length},stats(){const e={INFO:0,OK:0,WARN:0,ERROR:0,DEBUG:0};for(const t of this.entries)null!=e[t.level]&&e[t.level]++;return e}};let j=!1;function I(){j||(j=!0,requestAnimationFrame(()=>{j=!1,A(),O()}))}function A(){const e=document.getElementById("duanju-log-box");e&&"none"!==e.style.display&&(R.entries.length?(e.innerHTML=R.entries.map(e=>{const t=k[e.level]||"#e4e4e7";return`<span style="color:#525252;">[${R._fmt(e.ts)}]</span> <span style="color:${t};">[${String(e.level||"INFO").padEnd(5)}]</span> <span style="color:#e4e4e7;">${b(e.msg)}</span>`}).join("\n"),R.autoScroll&&(e.scrollTop=e.scrollHeight)):e.innerHTML='<span style="color:#71717a;">(暂无日志)</span>')}function O(){const e=document.getElementById("duanju-log-count");if(!e)return;const t=R.stats();e.innerHTML=`共 ${R.count()} 条 · <span style="color:${k.INFO};">I:${t.INFO}</span> <span style="color:${k.OK};">O:${t.OK}</span> <span style="color:${k.WARN};">W:${t.WARN}</span> <span style="color:${k.ERROR};">E:${t.ERROR}</span> <span style="color:${k.DEBUG};">D:${t.DEBUG}</span>`}
let D=null;function U(){const e=document.getElementById("duanju-status-box");if(!e||"none"===e.style.display)return;const n=C(),o=[];o.push(`URL          : ${location.href}`),o.push(`isRunning    : ${f}`),o.push(`shouldStop   : ${y.shouldStop}`),o.push("meta         : "+(n?"✅ 已解析":"❌ 未解析")),n&&(o.push(`  id         : ${n.id}`),o.push(`  name       : ${n.name}`),o.push(`  total      : ${n.total}`),o.push(`  currentEp  : ${n.currentEp}`)),o.push("--- 捕获统计 ---");let r=0;for(const[e,n]of t)r+=n.length,o.push(`  第${x(e)}集 : ${n.length} 条`);o.push(`捕获总数     : ${r}`),o.push(`结果集数     : ${L.length}`),o.push("--- 指纹头（自动推断） ---");try{const e=g(location.href);for(const[t,n]of Object.entries(e))o.push(`  ${t} : ${n}`)}catch(e){o.push(`  (读取失败: ${e.message})`)}o.push("--- DOM 探测 ---");const i=document.querySelectorAll('.series-episode-link[href*="/episode-"]').length;o.push(`选集网格     : ${i} 个链接`);const l=document.querySelector(".p-watch-caption-text")||document.querySelector("h1");o.push(`h1           : ${l?.textContent?.trim()||"(无)"}`);const s=document.querySelector("video");o.push(`video src    : ${s?.getAttribute("src")?.slice(0,60)||"(无)"}`),o.push("--- Performance ---");try{const e=performance.getEntriesByType("resource"),t=e.filter(e=>a(e.name));o.push(`资源条目数   : ${e.length}`),o.push(`.m3u8 条目数 : ${t.length}`)}catch(e){}e.textContent=o.join("\n")}
function C(){const e=r();if(!e)return null;let t="";
const n=document.querySelector(".p-watch-caption-text");if(n&&(t=(n.textContent||"").trim()),!t){const e=document.querySelector("[data-watch-sheet-title]");e&&(t=(e.getAttribute("data-work-title")||e.textContent||"").trim())}if(!t){const e=document.querySelector('.watch-topbar li[aria-current="page"]');e&&(t=(e.textContent||"").trim())}t||(t=document.title.replace(/\s*[-|_·].*$/,"").trim()),t||(t="柚子短剧");let o=0;return document.querySelectorAll('.series-episode-link[href*="/episode-"]').forEach(e=>{const t=e.getAttribute("href")?.match(/episode-(\d+)/);t&&(o=Math.max(o,parseInt(t[1],10)))}),o||(o=e.ep),o<e.ep&&(o=e.ep),{id:e.slug,season:e.season,total:o,currentEp:e.ep,name:t}}function N(e,t){return`${location.origin}/dramas/${e.id}/season-${e.season}/episode-${t}/`}
let L=[];function B(){return L}function F(e,t){return e.map(e=>({url:N(t,e.ep),title:`第${x(e.ep)}集`,timestamp:e.ep,epInfo:{start:e.ep,end:e.ep},baseTitle:t.name,videos:e.url?[e.url]:[],_error:e.error||null}))}
function P(e,t,n){const o=function(){let e=document.getElementById("duanju-ctxmenu");return e||(e=document.createElement("div"),e.id="duanju-ctxmenu",e.style.cssText="position:fixed;z-index:2147483647;background:#27272a;color:#e4e4e7;border:1px solid #3f3f46;border-radius:6px;padding:4px 0;min-width:280px;box-shadow:0 10px 30px rgba(0,0,0,0.65);font:12px/1.5 ui-monospace,SFMono-Regular,Menlo,monospace;display:none;user-select:none;",document.body.appendChild(e),document.addEventListener("click",()=>{e.style.display="none"},!0),document.addEventListener("scroll",()=>{e.style.display="none"},!0),window.addEventListener("blur",()=>{e.style.display="none"}),document.addEventListener("keydown",t=>{"Escape"===t.key&&(e.style.display="none")}),e)}();o.innerHTML=n.map((e,t)=>`<div class="duanju-ctx-item" data-idx="${t}" style="padding:6px 14px;cursor:pointer;white-space:nowrap;">${b(e.label)}</div>`).join(""),o.style.display="block",o.style.left="0px",o.style.top="0px";const r=o.getBoundingClientRect();let a=e,i=t;a+r.width>window.innerWidth-4&&(a=window.innerWidth-r.width-8),i+r.height>window.innerHeight-4&&(i=window.innerHeight-r.height-8),a<4&&(a=4),i<4&&(i=4),o.style.left=a+"px",o.style.top=i+"px",o.querySelectorAll(".duanju-ctx-item").forEach(e=>{e.onmouseenter=()=>e.style.background="#3f3f46",e.onmouseleave=()=>e.style.background="transparent",e.onclick=t=>{t.stopPropagation();try{n[+e.dataset.idx].onClick()}catch(e){console.error(e)}o.style.display="none"}})}function q(e,t,n){const o=t+".ts";return[{label:"📋 复制 m3u8 地址",onClick:()=>w(e).then(()=>H("✅ 已复制 m3u8 地址"))},{label:"📋 复制文件名",onClick:()=>w(o).then(()=>H("✅ 已复制文件名"))},{label:"📋 复制「文件名|地址」",onClick:()=>w(`${o}|${e}`).then(()=>H("✅ 已复制"))},{label:"📋 复制 Fluent-M3U8 条目",onClick:()=>w(T(t,e,n)).then(()=>H("✅ 已复制"))},{label:"📋 复制 N_m3u8DL-RE 命令",onClick:()=>w(function(e,t,n){const o=u.SAVE_DIR?u.SAVE_DIR.replace(/\\/g,"/"):"",r=[`N_m3u8DL-RE "${E(e)}"`];if(r.push(`--save-name "${E(t||"video")}"`),o&&r.push(`--save-dir "${E(o)}"`),u.EMBED_REFERER&&r.push(`--referer "${E(n||location.href)}"`),u.EMBED_USER_AGENT&&r.push(`-H "User-Agent: ${E(u.USER_AGENT)}"`),u.EMBED_COOKIE){const e=$();e&&r.push(`-H "Cookie: ${E(e)}"`)}return u.EMBED_ORIGIN&&r.push(`-H "Origin: ${E(S())}"`),r.join(" ")}(e,t,n)).then(()=>H("✅ 已复制"))},{label:"📋 复制指纹头（curl/工具用）",onClick:()=>{const t=g(e);w(Object.entries(t).map(([e,t])=>`${e}: ${t}`).join("\n")).then(()=>H("✅ 指纹头已复制"))}},{label:"🌐 在新标签页打开",onClick:()=>window.open(e,"_blank")}]}
function G(){let t=document.getElementById("duanju-panel");if(t&&t.dataset.yoVersion===e)return t;if(t)try{t.remove()}catch(e){}var n;t=document.createElement("div"),t.id="duanju-panel",t.dataset.yoVersion=e,t.style.cssText="position:fixed;top:12px;right:12px;z-index:2147483646;width:780px;max-width:94vw;max-height:90vh;overflow:auto;background:#18181b;color:#e4e4e7;font:12px/1.55 ui-monospace,Menlo,monospace;padding:14px;border-radius:10px;box-shadow:0 12px 48px rgba(0,0,0,0.75);border:1px solid #3f3f46;",t.innerHTML=`\n                <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">\n                    <b style="color:#fff;font-size:13px;">⚡ 柚子短剧 · Fluent-M3U8 三字段</b>\n                    <button id="duanju-close" style="padding:3px 10px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:4px;">✕</button>\n                </div>\n                <div style="margin-bottom:10px;display:flex;align-items:center;flex-wrap:wrap;gap:8px;">\n                    <button id="duanju-start" style="padding:8px 18px;cursor:pointer;background:#2563eb;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🚀 开始爬取</button>\n                    <button id="duanju-current" style="padding:8px 18px;cursor:pointer;background:#7c3aed;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🎬 抓取当前页</button>\n                    <button id="duanju-stop" style="padding:8px 12px;cursor:pointer;background:#dc2626;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;display:none;">⏹ 停止</button>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-referer" type="checkbox" checked> Referer</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cdnauth" type="checkbox" ${u.EMBED_CDN_AUTH?"checked":""}> x-cdn-auth</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-ua" type="checkbox" checked> UA</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cookie" type="checkbox" checked> Cookie</label>\n                    <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-origin" type="checkbox" checked> Origin</label>\n                    <span id="duanju-start-hint" style="color:#71717a;font-size:11px;flex-basis:100%;">就绪</span>\n                </div>\n                <div style="margin-bottom:10px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">\n                    <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;flex:1;min-width:280px;">保存目录:\n                        <input id="duanju-savedir" type="text" value="${u.SAVE_DIR}" style="flex:1;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:4px 8px;font:inherit;">\n                    </label>\n                    <label style="color:#a1a1aa;font-size:11px;">M3U8 格式:\n                        <select id="duanju-m3u8-format" style="background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:3px 6px;font:inherit;">\n                            <option value="fluent" selected>Fluent-M3U8</option>\n                            <option value="n-m3u8dl-re">N_m3u8DL-RE</option>\n                            <option value="url-only">仅 URL</option>\n                        </select>\n                    </label>\n                </div>\n                <div style="display:flex;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">\n                    <button id="duanju-copy-m3u8" style="padding:6px 16px;cursor:pointer;background:#0891b2;color:#fff;border:none;border-radius:5px;font-weight:bold;font-size:12px;">📋 复制 m3u8</button>\n                    <button id="duanju-preview" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">预览</button>\n                    <button id="duanju-log-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📜 日志</button>\n                    <button id="duanju-debug-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#a1a1aa;border:none;border-radius:5px;">🐛 Debug: OFF</button>\n                    <button id="duanju-status-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📊 状态</button>\n                </div>\n                <div id="duanju-aux-bar" style="display:none;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">\n                    <button id="duanju-log-copy" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📋 复制日志</button>\n                    <button id="duanju-log-download" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">💾 下载</button>\n                    <button id="duanju-log-clear" style="padding:5px 12px;cursor:pointer;background:#7f1d1d;color:#e4e4e7;border:none;border-radius:5px;">🗑 清空日志</button>\n                    <label style="color:#a1a1aa;font-size:11px;cursor:pointer;"><input id="duanju-autoscroll" type="checkbox" checked> 自动滚动</label>\n                    <span id="duanju-log-count" style="color:#71717a;font-size:11px;align-self:center;"></span>\n                </div>\n                <div id="duanju-status" style="color:#a1a1aa;margin-bottom:6px;">就绪</div>\n                <div id="duanju-progress" style="display:none;margin-bottom:10px;">\n                    <div style="height:6px;background:#27272a;border-radius:3px;overflow:hidden;">\n                        <div id="duanju-progress-bar" style="height:100%;width:0%;background:linear-gradient(90deg,#2563eb,#16a34a);transition:width 0.15s;"></div>\n                    </div>\n                </div>\n                <div id="duanju-summary" style="margin-bottom:10px;color:#a1a1aa;"></div>\n                <div id="duanju-list"></div>\n                <pre id="duanju-preview-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:300px;overflow:auto;color:#4ade80;font-size:11px;white-space:pre-wrap;word-break:break-all;"></pre>\n                <pre id="duanju-log-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:360px;overflow:auto;font-size:11px;white-space:pre-wrap;word-break:break-all;line-height:1.5;"></pre>\n                <pre id="duanju-status-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:280px;overflow:auto;color:#67e8f9;font-size:11px;white-space:pre-wrap;word-break:break-all;line-height:1.5;"></pre>\n            `,document.body.appendChild(t),(n=t.querySelector("#duanju-list"))&&!n.__duanjuCtxBound&&(n.__duanjuCtxBound=!0,n.addEventListener("contextmenu",e=>{const t=e.target.closest(".duanju-video-row");if(!t)return;e.preventDefault(),e.stopPropagation();const n=t.dataset.videoUrl||"",o=t.dataset.videoName||"video",r=t.dataset.videoReferer||location.href;n&&P(e.clientX,e.clientY,q(n,o,r))})),
u.M3U8_TXT_FORMAT="fluent";try{const e=t.querySelector("#duanju-m3u8-format");if(e){const t=e.closest("label");t?t.style.display="none":e.style.display="none"}}catch(e){}X(),t.querySelector("#duanju-close").onclick=()=>t.remove(),t.querySelector("#duanju-start").onclick=()=>te(),t.querySelector("#duanju-stop").onclick=()=>{y.shouldStop=!0,R.warn("用户请求停止"),H("⏹ 已请求停止...")},t.querySelector("#duanju-current").onclick=()=>setTimeout(()=>Z(),0),t.querySelector("#duanju-referer").onchange=e=>{u.EMBED_REFERER=e.target.checked},t.querySelector("#duanju-ua").onchange=e=>{u.EMBED_USER_AGENT=e.target.checked},t.querySelector("#duanju-cookie").onchange=e=>{u.EMBED_COOKIE=e.target.checked},t.querySelector("#duanju-origin").onchange=e=>{u.EMBED_ORIGIN=e.target.checked,t.querySelector("#duanju-cdnauth").onchange=e=>{u.EMBED_CDN_AUTH=e.target.checked}},t.querySelector("#duanju-savedir").oninput=e=>{u.SAVE_DIR=e.target.value.trim()},t.querySelector("#duanju-m3u8-format").onchange=e=>{u.M3U8_TXT_FORMAT=e.target.value,H("✅ 格式已切换: "+u.M3U8_TXT_FORMAT)},t.querySelector("#duanju-copy-m3u8").onclick=()=>{const e=B();if(!e.length)return void alert("还没有爬取结果");const t=Y(e);t.length?w(J(t)).then(()=>H("✅ 已复制")):alert("没有可导出的 m3u8 地址")},t.querySelector("#duanju-preview").onclick=()=>{const e=t.querySelector("#duanju-preview-box");if("block"===e.style.display)return void(e.style.display="none");const n=B(),o=W(n,u.M3U8_OUTPUT_SUFFIX);e.textContent=`[保存目录] ${u.SAVE_DIR}\n[M3U8 格式] ${u.M3U8_TXT_FORMAT}\n\n━━━ ${o} ━━━\n\n`+(J(Y(n))||"(空)"),e.style.display="block"};const o=t.querySelector("#duanju-aux-bar"),r=t.querySelector("#duanju-log-box"),a=t.querySelector("#duanju-status-box"),i=t.querySelector("#duanju-log-toggle"),l=t.querySelector("#duanju-debug-toggle"),s=t.querySelector("#duanju-status-toggle");function c(){const e="block"===r.style.display||"block"===a.style.display;o.style.display=e?"flex":"none"}i.onclick=()=>{const e="block"!==r.style.display;r.style.display=e?"block":"none",i.style.background=e?"#1e3a8a":"#3f3f46",c(),e&&(A(),O())},l.onclick=()=>{const e=!R.debugEnabled;R.setDebug(e),l.textContent="🐛 Debug: "+(e?"ON":"OFF"),l.style.color=e?"#4ade80":"#a1a1aa",l.style.background=e?"#14532d":"#3f3f46"},s.onclick=()=>{const e="block"!==a.style.display;a.style.display=e?"block":"none",s.style.background=e?"#1e3a8a":"#3f3f46",c(),e&&(U(),D||(D=setInterval(U,500)))},t.querySelector("#duanju-log-copy").onclick=()=>{const e=R.toText();e?w(e).then(()=>{R.info("日志已复制"),H("✅ 日志已复制")}):alert("暂无日志")},t.querySelector("#duanju-log-download").onclick=()=>{const e=R.toText();if(!e)return void alert("暂无日志");const t=new Blob([e],{type:"text/plain;charset=utf-8"}),n=URL.createObjectURL(t),o=new Date,r=e=>String(e).padStart(2,"0"),a=`yo_log_${o.getFullYear()}${r(o.getMonth()+1)}${r(o.getDate())}_${r(o.getHours())}${r(o.getMinutes())}${r(o.getSeconds())}.txt`,i=document.createElement("a");i.href=n,i.download=a,document.body.appendChild(i),i.click(),setTimeout(()=>{URL.revokeObjectURL(n),i.remove()},1e3),R.info(`日志已下载：${a}`)},t.querySelector("#duanju-log-clear").onclick=()=>{if(!confirm("确定清空所有日志？"))return;const e=R.count();R.clear(),R.info(`已清空 ${e} 条日志`),H("🗑 日志已清空")};const d=t.querySelector("#duanju-autoscroll");return d.checked=R.autoScroll,d.onchange=e=>R.setAutoScroll(e.target.checked),t}function H(e){const t=document.getElementById("duanju-status");t&&(t.textContent=e)}function z(e,t){const n=document.getElementById("duanju-progress"),o=document.getElementById("duanju-progress-bar");n&&o&&(n.style.display="block",o.style.width=(t>0?Math.round(100*e/t):0)+"%")}function X(){const e=document.getElementById("duanju-progress");e&&(e.style.display="none")}function V(e){const t=document.getElementById("duanju-start"),n=document.getElementById("duanju-current"),o=document.getElementById("duanju-stop"),r=document.getElementById("duanju-start-hint");t&&(e?(t.disabled=!0,t.textContent="⏳ 爬取中...",t.style.background="#525252",n&&(n.disabled=!0,n.style.opacity="0.5"),o&&(o.style.display="inline-block"),r&&(r.textContent="正在通过 iframe 加载每集并扫描 Performance...")):(t.disabled=!1,t.textContent="🚀 开始爬取",t.style.background="#2563eb",n&&(n.disabled=!1,n.style.opacity="1"),o&&(o.style.display="none"),r&&(r.textContent="点击按钮开始抓取全部集 m3u8"),X()))}
function W(e,t=""){return function(e){if(!e)return"untitled";let t=String(e).replace(/[<>:"/\\|?*\x00-\x1F]/g,"_").replace(/\s+/g," ").replace(/^[\s.]+|[\s.]+$/g,"").trim();return/^(CON|PRN|AUX|NUL|COM\d|LPT\d)$/i.test(t)&&(t="_"+t),t.length>80&&(t=t.slice(0,80).trim()),t||"untitled"}(function(e){const t=e.map(e=>(e.baseTitle||"").trim()).filter(Boolean);if(!t.length)return"柚子短剧";let n=t[0];for(let e=1;e<t.length;e++){let o=0;for(;o<n.length&&o<t[e].length&&n[o]===t[e][o];)o++;if(n=n.slice(0,o).trim(),!n)break}return n=n.replace(/[\s\-_·,，。.、:：]+$/,""),n&&n.length>=2?n:t[0]}(e))+(t||"")+u.OUTPUT_EXT}function K(e){const t=e.baseTitle||"",n=`第${x(e.seq)}集`;return t?`${t} ${e.original||n}`:e.original||n}function Y(e){const t=[];for(const n of e){const e=(n.videos||[]).filter(_);if(!e.length)continue;const o=n.url||location.href,{start:r=0,end:a=0}=n.epInfo||{},i=r>0&&a>=r,l=i&&r===a,s=n.baseTitle||"";for(let n=0;n<e.length;n++){let a=0,c="";l&&e.length>1?(a=r,c=v(e[n],n),c&&(c="_"+c)):i&&(a=r+n);const u=a>0?`第${x(a)}集${c}`:"",d={url:e[n],seq:a>0?a:n+1,original:u,baseTitle:s,referer:o,name:""};d.name=K(d),t.push(d)}}return t}function J(e){const t=u.SAVE_DIR?u.SAVE_DIR.replace(/\\/g,"/"):"";return e.map(e=>{const n=e.name||"video",o=e.referer||location.href;switch(u.M3U8_TXT_FORMAT){case"n-m3u8dl-re":{const r=[e.url,`--save-name "${E(n)}"`];if(t&&r.push(`--save-dir "${E(t)}"`),u.EMBED_REFERER&&r.push(`--referer "${E(o)}"`),u.EMBED_USER_AGENT&&r.push(`-H "User-Agent: ${E(u.USER_AGENT)}"`),u.EMBED_COOKIE){const e=$();e&&r.push(`-H "Cookie: ${E(e)}"`)}return u.EMBED_ORIGIN&&r.push(`-H "Origin: ${E(S())}"`),r.join(" ")}case"url-only":return e.url;default:return T(n,e.url,o)}}).join("\n")}
function Q(e){const t=document.getElementById("duanju-list"),n=document.getElementById("duanju-summary");if(!t)return;const o=Y(e),r=new Map;o.forEach(e=>r.set(e.url,e));const a=e.length?W(e,u.M3U8_OUTPUT_SUFFIX):"—";let i="";e.forEach((e,t)=>{i+='<div style="margin-bottom:12px;padding-bottom:10px;border-bottom:1px solid #27272a;">';const n=(e.videos||[]).filter(_),o=n.length&&r.get(n[0])?.name||e.title,a=n.length?"✅":e._error?"❌":"⏳";i+=`<div style="color:#fbbf24;font-weight:bold;">${a} [${t+1}] ${b(o)}</div>`,n.length?n.forEach(t=>{const n=r.get(t),o=n?n.name+".ts":"video.ts",a=n&&n.referer||e.url||location.href;i+=`<div class="duanju-video-row" data-video-url="${b(t)}" data-video-name="${b(n?n.name:"video")}" data-video-referer="${b(a)}" style="margin-left:6px;word-break:break-all;cursor:context-menu;padding:2px 4px;">\n                            <span style="color:#22d3ee;font-weight:bold;">${b(o)}</span>\n                            <div style="color:#4ade80;margin-left:6px;">${b(t)}</div>\n                        </div>`}):e._error?i+=`<div style="color:#f87171;margin-left:6px;font-size:11px;">❌ ${b(e._error)}</div>`:i+='<div style="color:#71717a;margin-left:6px;font-size:11px;">等待抓取…</div>',i+="</div>"}),t.innerHTML=i;const l=e.filter(e=>(e.videos||[]).some(_)).length,s=e.length-l;n.innerHTML=`\n                <span style="color:#4ade80;">✓ ${l}</span> / <span style="color:#f87171;">✗ ${s}</span> · 共 ${e.length} 集 ·\n                <span style="color:#22d3ee;">${o.length}</span> 条<br>\n                <span style="color:#e4e4e7;">📄 文件名: </span><span style="color:#22d3ee;">${b(a)}</span>\n                <span style="color:#71717a;">(${o.length} 行 · ${b(u.M3U8_TXT_FORMAT)})</span>\n            `,function(e){L=e||[];try{GM_setValue("yo_current",JSON.stringify(L))}catch(e){}}(e),O()}
async function Z(){if(!h){h=!0;try{G();const e=C();if(!e)return void alert("请进入某集播放页（URL 需包含 /dramas/<slug>/season-N/episode-N/）");H("⏳ 扫描 Performance 中..."),c();let n=t.get(e.currentEp)||[];for(let o=0;o<20&&!n.length;o++)await m(u.PERFORMANCE_POLL_MS),c(),n=t.get(e.currentEp)||[],n.length||H(`⏳ 等待 m3u8 出现... (${Math.round(.6*(o+1))}s)`);if(!n.length)return R.warn(`第${x(e.currentEp)}集 仍未捕获。请先点击页面播放按钮，等视频开始播放后再试。`),void H("⚠️ 未捕获 m3u8，请先点击页面播放按钮");Q(F([{ep:e.currentEp,url:n[0]}],e)),R.ok(`抓取当前页 · 第${e.currentEp}集 · ${n[0].slice(0,90)}`),H(`✅ 第${e.currentEp}集已提取`)}finally{h=!1}}}
function ee(e,t){return new Promise(n=>{try{GM_xmlhttpRequest({method:"GET",url:e,timeout:u.IFRAME_TIMEOUT_MS,headers:{Referer:location.href,"User-Agent":navigator.userAgent||""},onload:function(e){const o=function(e){if(!e)return null;const t=[],n=/"contentUrl"\s*:\s*"([^"]+?\.m3u8[^"]*)"/gi;
let o;for(;null!==(o=n.exec(e));)try{t.push(o[1].replace(/\\\//g,"/"))}catch(e){}
const r=/https?:\/\/[^"'\s<>]+?\/media\/[^"'\s<>]+?\/master\.m3u8/gi;for(;null!==(o=r.exec(e));)t.push(o[0]);if(!t.length)return null;
let a=t.find(e=>/master\.m3u8/i.test(e))||t[0];try{a=new URL(a,location.href).href}catch(e){}return a}(e&&e.responseText);o?(R.ok(`第${x(t)}集 ✅ [GM HTML]`),n([o])):n([])},onerror:function(){n([])},ontimeout:function(){n([])}})}catch(e){n([])}})}async function te(){if(f)return;G();const e=C();if(!e)return R.error("无法解析剧集信息"),void H("❌ 请进入播放页");R.info("══════════════════════════════════════"),R.info(`🚀 开始 | ${e.name} | ID=${e.id} | 总集=${e.total} | 当前=${e.currentEp}`),f=!0,y.shouldStop=!1,V(!0),z(0,e.total);const n=performance.now();s(),l(),c();const o=[];let r=0;const a=t.get(e.currentEp)||[];a.length?(o.push({ep:e.currentEp,url:a[0]}),R.ok(`第${x(e.currentEp)}集 ✅ [主窗口 Performance]`),r++,z(r,e.total)):R.warn(`第${x(e.currentEp)}集 ⚠️ 主窗口尚未捕获，将走 iframe`);const i=function(e){const t=new Map;document.querySelectorAll('.series-episode-link[href*="/episode-"]').forEach(e=>{const n=e.getAttribute("href"),o=n?.match(/episode-(\d+)/);o&&t.set(parseInt(o[1],10),new URL(n,location.origin).href)});const n=[];for(let o=1;o<=e.total;o++)n.push({ep:o,url:t.get(o)||N(e,o)});return n}(e).filter(t=>t.ep!==e.currentEp||!a.length),d=i.map(({ep:t,url:n})=>async()=>{if(y.shouldStop)return r++,z(r,e.total),{ep:t,url:null,error:"已取消"};H(`⚡ ${r}/${e.total} · iframe 抓取第${x(t)}集...`);let o=await ee(n,t);var a,i;return o.length||(o=await(a=n,i=t,new Promise(e=>{const t=document.createElement("iframe");t.style.cssText="position:fixed;left:-9999px;top:-9999px;width:1280px;height:720px;border:0;visibility:hidden;",t.src=a;let n=!1;const o=[];let r=null,l=null;const s=a=>{if(!n){n=!0,r&&clearTimeout(r),l&&window.removeEventListener("message",l);try{t.remove()}catch(e){}R.debug(`iframe 完成 · 第${i}集 · ${a} · 捕获=${o.length}`),e(o)}};l=e=>{e.data&&"yo-m3u8"===e.data.type&&e.data.ep===i&&(o.includes(e.data.url)||o.push(e.data.url),r&&clearTimeout(r),r=setTimeout(()=>s("captured"),u.IFRAME_SETTLE_MS))},window.addEventListener("message",l),t.addEventListener("load",()=>{try{const e=t.contentDocument;if(!e)return;
try{const t=e.querySelector("#youzi-browser-age-confirmation:not([open])"),n=e.querySelector("#youzi-browser-age-confirmation .age-continue");t&&n&&n.click()}catch(e){}setTimeout(()=>{try{
const t=e.querySelector("#start-playback, .player-start, #toggle-play, .player-center-transport button");t&&t.click()}catch(e){}
setTimeout(()=>{try{const t=e.querySelector("#toggle-play, #start-playback, .player-start");t&&t.click()}catch(e){}},600)},200)}catch(e){}}),setTimeout(()=>s("timeout"),u.IFRAME_TIMEOUT_MS),document.body.appendChild(t)}))),r++,z(r,e.total),o.length?(R.ok(`第${x(t)}集 ✅ [iframe]`),{ep:t,url:o[0]}):(R.warn(`第${x(t)}集 ⚠️ iframe 未捕获`),{ep:t,url:null,error:"iframe 未捕获"})}),p=await async function(e,t){const n=[],o=[];for(const r of t){const a=Promise.resolve().then(()=>r());if(n.push(a),e<=t.length){const t=a.then(()=>o.splice(o.indexOf(t),1),()=>o.splice(o.indexOf(t),1));o.push(t),o.length>=e&&await Promise.race(o)}}return Promise.all(n)}(u.CONCURRENCY,d);o.push(...p),o.sort((e,t)=>e.ep-t.ep),Q(F(o,e));const g=o.filter(e=>e.url).length,h=((performance.now()-n)/1e3).toFixed(1);R.info(`📊 完成: 成功 ${g}/${o.length} · 用时 ${h}s`),H(`✅ ${g}/${o.length} 集 · ${h}s`),f=!1,V(!1),y.shouldStop=!1}
function ne(){if(!document.body)return void setTimeout(ne,100);R.load(),G();const t=document.getElementById("duanju-debug-toggle");t&&(t.textContent="🐛 Debug: "+(R.debugEnabled?"ON":"OFF"),t.style.color=R.debugEnabled?"#4ade80":"#a1a1aa",t.style.background=R.debugEnabled?"#14532d":"#3f3f46");const n=document.getElementById("duanju-autoscroll");n&&(n.checked=R.autoScroll),R.info(`面板就绪 (${e}) | ${location.host}${location.pathname}`);
try{const e=g(location.href);R.debug("指纹头:\n"+Object.entries(e).map(([e,t])=>`  ${e}: ${t}`).join("\n"))}catch(e){}window.addEventListener("yo-m3u8",e=>{const{ep:t}=e.detail||{};R.ok(`捕获 · 第${x(t)}集 m3u8`),H(`✅ 第${t}集已捕获，可点「抓取当前页」`)}),s(),l(),setTimeout(s,500),setTimeout(c,800),setTimeout(c,2e3);let o=0;const r=setInterval(()=>{o++;const e=C();if(e){clearInterval(r),R.info(`就绪 | ${e.name} | ${e.total}集 | 当前${e.currentEp}集`),H(`就绪 · ${e.name} · 共${e.total}集`);const t=document.getElementById("duanju-start-hint");t&&(t.textContent="点击「开始爬取」批量抓取（iframe 模式）")}else o>60&&(clearInterval(r),R.warn("meta 解析超时，请确认在 /dramas/<slug>/season-N/episode-N/ 页面"),H("⚠️ 请进入播放页"))},100)}GM_registerMenuCommand("🎬 抓取当前页视频",()=>{G(),Z()}),GM_registerMenuCommand("🚀 打开面板 / 抓取全部集",()=>{G(),te()}),GM_registerMenuCommand("🐛 切换 Debug 模式",()=>{G(),R.setDebug(!R.debugEnabled);const e=document.getElementById("duanju-debug-toggle");e&&(e.textContent="🐛 Debug: "+(R.debugEnabled?"ON":"OFF"),e.style.color=R.debugEnabled?"#4ade80":"#a1a1aa",e.style.background=R.debugEnabled?"#14532d":"#3f3f46")}),GM_registerMenuCommand("📜 导出日志到剪贴板",()=>{G();const e=R.toText();e?w(e).then(()=>{R.info("日志已复制"),alert("日志已复制（"+R.count()+" 条）")}):alert("暂无日志")}),"loading"===document.readyState?document.addEventListener("DOMContentLoaded",ne):ne()}()}();
