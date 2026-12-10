var Oa=Object.defineProperty;var ot=e=>{throw TypeError(e)};var Ea=(e,t,a)=>t in e?Oa(e,t,{enumerable:!0,configurable:!0,writable:!0,value:a}):e[t]=a;var fe=(e,t,a)=>Ea(e,typeof t!="symbol"?t+"":t,a),Pa=(e,t,a)=>t.has(e)||ot("Cannot "+a),me=(e,t)=>Object(t)!==t?ot('Cannot use the "in" operator on this value'):e.has(t);var ge=(e,t,a)=>t.has(e)?ot("Cannot add the same private member more than once"):t instanceof WeakSet?t.add(e):t.set(e,a);var st=(e,t,a)=>(Pa(e,t,"access private method"),a);(function(){const t=document.createElement("link").relList;if(t&&t.supports&&t.supports("modulepreload"))return;for(const r of document.querySelectorAll('link[rel="modulepreload"]'))i(r);new MutationObserver(r=>{for(const o of r)if(o.type==="childList")for(const s of o.addedNodes)s.tagName==="LINK"&&s.rel==="modulepreload"&&i(s)}).observe(document,{childList:!0,subtree:!0});function a(r){const o={};return r.integrity&&(o.integrity=r.integrity),r.referrerPolicy&&(o.referrerPolicy=r.referrerPolicy),r.crossOrigin==="use-credentials"?o.credentials="include":r.crossOrigin==="anonymous"?o.credentials="omit":o.credentials="same-origin",o}function i(r){if(r.ep)return;r.ep=!0;const o=a(r);fetch(r.href,o)}})();function nr(e,t){return Object.is(e,t)}let A=null,oe=!1,ye=1;const xe=Symbol("SIGNAL");function Q(e){const t=A;return A=e,t}function Aa(){return A}function Ia(){return oe}const kt={version:0,lastCleanEpoch:0,dirty:!1,producerNode:void 0,producerLastReadVersion:void 0,producerIndexOfThis:void 0,nextProducerIndex:0,liveConsumerNode:void 0,liveConsumerIndexOfThis:void 0,consumerAllowSignalWrites:!1,consumerIsAlwaysLive:!1,producerMustRecompute:()=>!1,producerRecomputeValue:()=>{},consumerMarkedDirty:()=>{},consumerOnSignalRead:()=>{}};function Xe(e){if(oe)throw new Error(typeof ngDevMode<"u"&&ngDevMode?"Assertion error: signal read during notification phase":"");if(A===null)return;A.consumerOnSignalRead(e);const t=A.nextProducerIndex++;if(J(A),t<A.producerNode.length&&A.producerNode[t]!==e&&bt(A)){const a=A.producerNode[t];et(a,A.producerIndexOfThis[t])}A.producerNode[t]!==e&&(A.producerNode[t]=e,A.producerIndexOfThis[t]=bt(A)?dr(e,A,t):0),A.producerLastReadVersion[t]=e.version}function Ta(){ye++}function lr(e){if(!(!e.dirty&&e.lastCleanEpoch===ye)){if(!e.producerMustRecompute(e)&&!Na(e)){e.dirty=!1,e.lastCleanEpoch=ye;return}e.producerRecomputeValue(e),e.dirty=!1,e.lastCleanEpoch=ye}}function cr(e){if(e.liveConsumerNode===void 0)return;const t=oe;oe=!0;try{for(const a of e.liveConsumerNode)a.dirty||Da(a)}finally{oe=t}}function La(){return A?.consumerAllowSignalWrites!==!1}function Da(e){e.dirty=!0,cr(e),e.consumerMarkedDirty?.call(e.wrapper??e)}function Ra(e){return e&&(e.nextProducerIndex=0),Q(e)}function ja(e,t){if(Q(t),!(!e||e.producerNode===void 0||e.producerIndexOfThis===void 0||e.producerLastReadVersion===void 0)){if(bt(e))for(let a=e.nextProducerIndex;a<e.producerNode.length;a++)et(e.producerNode[a],e.producerIndexOfThis[a]);for(;e.producerNode.length>e.nextProducerIndex;)e.producerNode.pop(),e.producerLastReadVersion.pop(),e.producerIndexOfThis.pop()}}function Na(e){J(e);for(let t=0;t<e.producerNode.length;t++){const a=e.producerNode[t],i=e.producerLastReadVersion[t];if(i!==a.version||(lr(a),i!==a.version))return!0}return!1}function dr(e,t,a){if(zt(e),J(e),e.liveConsumerNode.length===0){e.watched?.call(e.wrapper);for(let i=0;i<e.producerNode.length;i++)e.producerIndexOfThis[i]=dr(e.producerNode[i],e,i)}return e.liveConsumerIndexOfThis.push(a),e.liveConsumerNode.push(t)-1}function et(e,t){if(zt(e),J(e),typeof ngDevMode<"u"&&ngDevMode&&t>=e.liveConsumerNode.length)throw new Error(`Assertion error: active consumer index ${t} is out of bounds of ${e.liveConsumerNode.length} consumers)`);if(e.liveConsumerNode.length===1){e.unwatched?.call(e.wrapper);for(let i=0;i<e.producerNode.length;i++)et(e.producerNode[i],e.producerIndexOfThis[i])}const a=e.liveConsumerNode.length-1;if(e.liveConsumerNode[t]=e.liveConsumerNode[a],e.liveConsumerIndexOfThis[t]=e.liveConsumerIndexOfThis[a],e.liveConsumerNode.length--,e.liveConsumerIndexOfThis.length--,t<e.liveConsumerNode.length){const i=e.liveConsumerIndexOfThis[t],r=e.liveConsumerNode[t];J(r),r.producerIndexOfThis[i]=t}}function bt(e){return e.consumerIsAlwaysLive||(e?.liveConsumerNode?.length??0)>0}function J(e){e.producerNode??=[],e.producerIndexOfThis??=[],e.producerLastReadVersion??=[]}function zt(e){e.liveConsumerNode??=[],e.liveConsumerIndexOfThis??=[]}function ur(e){if(lr(e),Xe(e),e.value===pt)throw e.error;return e.value}function Fa(e){const t=Object.create(Ka);t.computation=e;const a=()=>ur(t);return a[xe]=t,a}const nt=Symbol("UNSET"),lt=Symbol("COMPUTING"),pt=Symbol("ERRORED"),Ka={...kt,value:nt,dirty:!0,error:null,equal:nr,producerMustRecompute(e){return e.value===nt||e.value===lt},producerRecomputeValue(e){if(e.value===lt)throw new Error("Detected cycle in computations.");const t=e.value;e.value=lt;const a=Ra(e);let i,r=!1;try{i=e.computation.call(e.wrapper),r=t!==nt&&t!==pt&&e.equal.call(e.wrapper,t,i)}catch(o){i=pt,e.error=o}finally{ja(e,a)}if(r){e.value=t;return}e.value=i,e.version++}};function Ma(){throw new Error}let Ba=Ma;function Ua(){Ba()}function qa(e){const t=Object.create(Wa);t.value=e;const a=()=>(Xe(t),t.value);return a[xe]=t,a}function Ha(){return Xe(this),this.value}function Va(e,t){La()||Ua(),e.equal.call(e.wrapper,e.value,t)||(e.value=t,Za(e))}const Wa={...kt,equal:nr,value:void 0};function Za(e){e.version++,Ta(),cr(e)}const T=Symbol("node");var L;(e=>{var i,r,Ga,s,l,Ya;i=T;class t{constructor(k,c={}){ge(this,r);fe(this,i);const u=qa(k)[xe];if(this[T]=u,u.wrapper=this,c){const S=c.equals;S&&(u.equal=S),u.watched=c[e.subtle.watched],u.unwatched=c[e.subtle.unwatched]}}get(){if(!(0,e.isState)(this))throw new TypeError("Wrong receiver type for Signal.State.prototype.get");return Ha.call(this[T])}set(k){if(!(0,e.isState)(this))throw new TypeError("Wrong receiver type for Signal.State.prototype.set");if(Ia())throw new Error("Writes to signals not permitted during Watcher callback");const c=this[T];Va(c,k)}}r=new WeakSet,Ga=function(){},e.isState=k=>typeof k=="object"&&me(r,k),e.State=t,s=T;class a{constructor(k,c){ge(this,l);fe(this,s);const u=Fa(k)[xe];if(u.consumerAllowSignalWrites=!0,this[T]=u,u.wrapper=this,c){const S=c.equals;S&&(u.equal=S),u.watched=c[e.subtle.watched],u.unwatched=c[e.subtle.unwatched]}}get(){if(!(0,e.isComputed)(this))throw new TypeError("Wrong receiver type for Signal.Computed.prototype.get");return ur(this[T])}}l=new WeakSet,Ya=function(){},e.isComputed=k=>typeof k=="object"&&me(l,k),e.Computed=a,(p=>{var re,M,Qa,ft;function k(I){let _,g=null;try{g=Q(null),_=I()}finally{Q(g)}return _}p.untrack=k;function c(I){if(!(0,e.isComputed)(I)&&!(0,e.isWatcher)(I))throw new TypeError("Called introspectSources without a Computed or Watcher argument");return I[T].producerNode?.map(_=>_.wrapper)??[]}p.introspectSources=c;function C(I){if(!(0,e.isComputed)(I)&&!(0,e.isState)(I))throw new TypeError("Called introspectSinks without a Signal argument");return I[T].liveConsumerNode?.map(_=>_.wrapper)??[]}p.introspectSinks=C;function u(I){if(!(0,e.isComputed)(I)&&!(0,e.isState)(I))throw new TypeError("Called hasSinks without a Signal argument");const _=I[T].liveConsumerNode;return _?_.length>0:!1}p.hasSinks=u;function S(I){if(!(0,e.isComputed)(I)&&!(0,e.isWatcher)(I))throw new TypeError("Called hasSources without a Computed or Watcher argument");const _=I[T].producerNode;return _?_.length>0:!1}p.hasSources=S,re=T;class N{constructor(_){ge(this,M);fe(this,re);let g=Object.create(kt);g.wrapper=this,g.consumerMarkedDirty=_,g.consumerIsAlwaysLive=!0,g.consumerAllowSignalWrites=!1,g.producerNode=[],this[T]=g}watch(..._){if(!(0,e.isWatcher)(this))throw new TypeError("Called unwatch without Watcher receiver");st(this,M,ft).call(this,_);const g=this[T];g.dirty=!1;const R=Q(g);for(const pe of _)Xe(pe[T]);Q(R)}unwatch(..._){if(!(0,e.isWatcher)(this))throw new TypeError("Called unwatch without Watcher receiver");st(this,M,ft).call(this,_);const g=this[T];J(g);for(let R=g.producerNode.length-1;R>=0;R--)if(_.includes(g.producerNode[R].wrapper)){et(g.producerNode[R],g.producerIndexOfThis[R]);const pe=g.producerNode.length-1;if(g.producerNode[R]=g.producerNode[pe],g.producerIndexOfThis[R]=g.producerIndexOfThis[pe],g.producerNode.length--,g.producerIndexOfThis.length--,g.nextProducerIndex--,R<g.producerNode.length){const _a=g.producerIndexOfThis[R],Nt=g.producerNode[R];zt(Nt),Nt.liveConsumerIndexOfThis[_a]=R}}}getPending(){if(!(0,e.isWatcher)(this))throw new TypeError("Called getPending without Watcher receiver");return this[T].producerNode.filter(g=>g.dirty).map(g=>g.wrapper)}}M=new WeakSet,Qa=function(){},ft=function(_){for(const g of _)if(!(0,e.isComputed)(g)&&!(0,e.isState)(g))throw new TypeError("Called watch/unwatch without a Computed or State argument")},e.isWatcher=_=>me(M,_),p.Watcher=N;function te(){return Aa()?.wrapper}p.currentComputed=te,p.watched=Symbol("watched"),p.unwatched=Symbol("unwatched")})(e.subtle||(e.subtle={}))})(L||(L={}));let ct=!1;const Ft=new L.subtle.Watcher(()=>{ct||(ct=!0,queueMicrotask(()=>{ct=!1;for(const e of Ft.getPending())e.get();Ft.watch()}))}),Ja=Symbol("SignalWatcherBrand"),Xa=new FinalizationRegistry(e=>{e.unwatch(...L.subtle.introspectSources(e))}),Kt=new WeakMap;function $(e){return e[Ja]===!0?(console.warn("SignalWatcher should not be applied to the same class more than once."),e):class extends e{constructor(){super(...arguments),this._$St=new Map,this._$So=new L.State(0),this._$Si=!1}_$Sl(){var t,a;const i=[],r=[];this._$St.forEach((s,l)=>{(s?.beforeUpdate?i:r).push(l)});const o=(t=this.h)===null||t===void 0?void 0:t.getPending().filter(s=>s!==this._$Su&&!this._$St.has(s));i.forEach(s=>s.get()),(a=this._$Su)===null||a===void 0||a.get(),o.forEach(s=>s.get()),r.forEach(s=>s.get())}_$Sv(){this.isUpdatePending||queueMicrotask(()=>{this.isUpdatePending||this._$Sl()})}_$S_(){if(this.h!==void 0)return;this._$Su=new L.Computed(()=>{this._$So.get(),super.performUpdate()});const t=this.h=new L.subtle.Watcher(function(){const a=Kt.get(this);a!==void 0&&(a._$Si===!1&&(new Set(this.getPending()).has(a._$Su)?a.requestUpdate():a._$Sv()),this.watch())});Kt.set(t,this),Xa.register(this,t),t.watch(this._$Su),t.watch(...Array.from(this._$St).map(([a])=>a))}_$Sp(){if(this.h===void 0)return;let t=!1;this.h.unwatch(...L.subtle.introspectSources(this.h).filter(a=>{var i;const r=((i=this._$St.get(a))===null||i===void 0?void 0:i.manualDispose)!==!0;return r&&this._$St.delete(a),t||(t=!r),r})),t||(this._$Su=void 0,this.h=void 0,this._$St.clear())}updateEffect(t,a){var i;this._$S_();const r=new L.Computed(()=>{t()});return this.h.watch(r),this._$St.set(r,a),(i=a?.beforeUpdate)!==null&&i!==void 0&&i?L.subtle.untrack(()=>r.get()):this.updateComplete.then(()=>L.subtle.untrack(()=>r.get())),()=>{this._$St.delete(r),this.h.unwatch(r),this.isConnected===!1&&this._$Sp()}}performUpdate(){this.isUpdatePending&&(this._$S_(),this._$Si=!0,this._$So.set(this._$So.get()+1),this._$Si=!1,this._$Sl())}connectedCallback(){super.connectedCallback(),this.requestUpdate()}disconnectedCallback(){super.disconnectedCallback(),queueMicrotask(()=>{this.isConnected===!1&&this._$Sp()})}}}const F={ATTRIBUTE:1,CHILD:2,PROPERTY:3,BOOLEAN_ATTRIBUTE:4},Ct=e=>(...t)=>({_$litDirective$:e,values:t});let St=class{constructor(t){}get _$AU(){return this._$AM._$AU}_$AT(t,a,i){this._$Ct=t,this._$AM=a,this._$Ci=i}_$AS(t,a){return this.update(t,a)}update(t,a){return this.render(...a)}};const _t=globalThis,Mt=e=>e,$e=_t.trustedTypes,Bt=$e?$e.createPolicy("lit-html",{createHTML:e=>e}):void 0,vr="$lit$",K=`lit$${Math.random().toFixed(9).slice(2)}$`,hr="?"+K,ei=`<${hr}>`,V=document,ne=()=>V.createComment(""),le=e=>e===null||typeof e!="object"&&typeof e!="function",Ot=Array.isArray,ti=e=>Ot(e)||typeof e?.[Symbol.iterator]=="function",dt=`[ 	
\f\r]`,ae=/<(?:(!--|\/[^a-zA-Z])|(\/?[a-zA-Z][^>\s]*)|(\/?$))/g,Ut=/-->/g,qt=/>/g,B=RegExp(`>|${dt}(?:([^\\s"'>=/]+)(${dt}*=${dt}*(?:[^ 	
\f\r"'\`<>=]|("|')|))|$)`,"g"),Ht=/'/g,Vt=/"/g,br=/^(?:script|style|textarea|title)$/i,ri=e=>(t,...a)=>({_$litType$:e,strings:t,values:a}),n=ri(1),j=Symbol.for("lit-noChange"),P=Symbol.for("lit-nothing"),Wt=new WeakMap,q=V.createTreeWalker(V,129);function pr(e,t){if(!Ot(e)||!e.hasOwnProperty("raw"))throw Error("invalid template strings array");return Bt!==void 0?Bt.createHTML(t):t}const ai=(e,t)=>{const a=e.length-1,i=[];let r,o=t===2?"<svg>":t===3?"<math>":"",s=ae;for(let l=0;l<a;l++){const d=e[l];let p,k,c=-1,C=0;for(;C<d.length&&(s.lastIndex=C,k=s.exec(d),k!==null);)C=s.lastIndex,s===ae?k[1]==="!--"?s=Ut:k[1]!==void 0?s=qt:k[2]!==void 0?(br.test(k[2])&&(r=RegExp("</"+k[2],"g")),s=B):k[3]!==void 0&&(s=B):s===B?k[0]===">"?(s=r??ae,c=-1):k[1]===void 0?c=-2:(c=s.lastIndex-k[2].length,p=k[1],s=k[3]===void 0?B:k[3]==='"'?Vt:Ht):s===Vt||s===Ht?s=B:s===Ut||s===qt?s=ae:(s=B,r=void 0);const u=s===B&&e[l+1].startsWith("/>")?" ":"";o+=s===ae?d+ei:c>=0?(i.push(p),d.slice(0,c)+vr+d.slice(c)+K+u):d+K+(c===-2?l:u)}return[pr(e,o+(e[a]||"<?>")+(t===2?"</svg>":t===3?"</math>":"")),i]};let mt=class fr{constructor({strings:t,_$litType$:a},i){let r;this.parts=[];let o=0,s=0;const l=t.length-1,d=this.parts,[p,k]=ai(t,a);if(this.el=fr.createElement(p,i),q.currentNode=this.el.content,a===2||a===3){const c=this.el.content.firstChild;c.replaceWith(...c.childNodes)}for(;(r=q.nextNode())!==null&&d.length<l;){if(r.nodeType===1){if(r.hasAttributes())for(const c of r.getAttributeNames())if(c.endsWith(vr)){const C=k[s++],u=r.getAttribute(c).split(K),S=/([.?@])?(.*)/.exec(C);d.push({type:1,index:o,name:S[2],strings:u,ctor:S[1]==="."?oi:S[1]==="?"?si:S[1]==="@"?ni:tt}),r.removeAttribute(c)}else c.startsWith(K)&&(d.push({type:6,index:o}),r.removeAttribute(c));if(br.test(r.tagName)){const c=r.textContent.split(K),C=c.length-1;if(C>0){r.textContent=$e?$e.emptyScript:"";for(let u=0;u<C;u++)r.append(c[u],ne()),q.nextNode(),d.push({type:2,index:++o});r.append(c[C],ne())}}}else if(r.nodeType===8)if(r.data===hr)d.push({type:2,index:o});else{let c=-1;for(;(c=r.data.indexOf(K,c+1))!==-1;)d.push({type:7,index:o}),c+=K.length-1}o++}}static createElement(t,a){const i=V.createElement("template");return i.innerHTML=t,i}};function X(e,t,a=e,i){if(t===j)return t;let r=i!==void 0?a._$Co?.[i]:a._$Cl;const o=le(t)?void 0:t._$litDirective$;return r?.constructor!==o&&(r?._$AO?.(!1),o===void 0?r=void 0:(r=new o(e),r._$AT(e,a,i)),i!==void 0?(a._$Co??=[])[i]=r:a._$Cl=r),r!==void 0&&(t=X(e,r._$AS(e,t.values),r,i)),t}class ii{constructor(t,a){this._$AV=[],this._$AN=void 0,this._$AD=t,this._$AM=a}get parentNode(){return this._$AM.parentNode}get _$AU(){return this._$AM._$AU}u(t){const{el:{content:a},parts:i}=this._$AD,r=(t?.creationScope??V).importNode(a,!0);q.currentNode=r;let o=q.nextNode(),s=0,l=0,d=i[0];for(;d!==void 0;){if(s===d.index){let p;d.type===2?p=new ee(o,o.nextSibling,this,t):d.type===1?p=new d.ctor(o,d.name,d.strings,this,t):d.type===6&&(p=new li(o,this,t)),this._$AV.push(p),d=i[++l]}s!==d?.index&&(o=q.nextNode(),s++)}return q.currentNode=V,r}p(t){let a=0;for(const i of this._$AV)i!==void 0&&(i.strings!==void 0?(i._$AI(t,i,a),a+=i.strings.length-2):i._$AI(t[a])),a++}}class ee{get _$AU(){return this._$AM?._$AU??this._$Cv}constructor(t,a,i,r){this.type=2,this._$AH=P,this._$AN=void 0,this._$AA=t,this._$AB=a,this._$AM=i,this.options=r,this._$Cv=r?.isConnected??!0}get parentNode(){let t=this._$AA.parentNode;const a=this._$AM;return a!==void 0&&t?.nodeType===11&&(t=a.parentNode),t}get startNode(){return this._$AA}get endNode(){return this._$AB}_$AI(t,a=this){t=X(this,t,a),le(t)?t===P||t==null||t===""?(this._$AH!==P&&this._$AR(),this._$AH=P):t!==this._$AH&&t!==j&&this._(t):t._$litType$!==void 0?this.$(t):t.nodeType!==void 0?this.T(t):ti(t)?this.k(t):this._(t)}O(t){return this._$AA.parentNode.insertBefore(t,this._$AB)}T(t){this._$AH!==t&&(this._$AR(),this._$AH=this.O(t))}_(t){this._$AH!==P&&le(this._$AH)?this._$AA.nextSibling.data=t:this.T(V.createTextNode(t)),this._$AH=t}$(t){const{values:a,_$litType$:i}=t,r=typeof i=="number"?this._$AC(t):(i.el===void 0&&(i.el=mt.createElement(pr(i.h,i.h[0]),this.options)),i);if(this._$AH?._$AD===r)this._$AH.p(a);else{const o=new ii(r,this),s=o.u(this.options);o.p(a),this.T(s),this._$AH=o}}_$AC(t){let a=Wt.get(t.strings);return a===void 0&&Wt.set(t.strings,a=new mt(t)),a}k(t){Ot(this._$AH)||(this._$AH=[],this._$AR());const a=this._$AH;let i,r=0;for(const o of t)r===a.length?a.push(i=new ee(this.O(ne()),this.O(ne()),this,this.options)):i=a[r],i._$AI(o),r++;r<a.length&&(this._$AR(i&&i._$AB.nextSibling,r),a.length=r)}_$AR(t=this._$AA.nextSibling,a){for(this._$AP?.(!1,!0,a);t!==this._$AB;){const i=Mt(t).nextSibling;Mt(t).remove(),t=i}}setConnected(t){this._$AM===void 0&&(this._$Cv=t,this._$AP?.(t))}}class tt{get tagName(){return this.element.tagName}get _$AU(){return this._$AM._$AU}constructor(t,a,i,r,o){this.type=1,this._$AH=P,this._$AN=void 0,this.element=t,this.name=a,this._$AM=r,this.options=o,i.length>2||i[0]!==""||i[1]!==""?(this._$AH=Array(i.length-1).fill(new String),this.strings=i):this._$AH=P}_$AI(t,a=this,i,r){const o=this.strings;let s=!1;if(o===void 0)t=X(this,t,a,0),s=!le(t)||t!==this._$AH&&t!==j,s&&(this._$AH=t);else{const l=t;let d,p;for(t=o[0],d=0;d<o.length-1;d++)p=X(this,l[i+d],a,d),p===j&&(p=this._$AH[d]),s||=!le(p)||p!==this._$AH[d],p===P?t=P:t!==P&&(t+=(p??"")+o[d+1]),this._$AH[d]=p}s&&!r&&this.j(t)}j(t){t===P?this.element.removeAttribute(this.name):this.element.setAttribute(this.name,t??"")}}class oi extends tt{constructor(){super(...arguments),this.type=3}j(t){this.element[this.name]=t===P?void 0:t}}class si extends tt{constructor(){super(...arguments),this.type=4}j(t){this.element.toggleAttribute(this.name,!!t&&t!==P)}}class ni extends tt{constructor(t,a,i,r,o){super(t,a,i,r,o),this.type=5}_$AI(t,a=this){if((t=X(this,t,a,0)??P)===j)return;const i=this._$AH,r=t===P&&i!==P||t.capture!==i.capture||t.once!==i.once||t.passive!==i.passive,o=t!==P&&(i===P||r);r&&this.element.removeEventListener(this.name,this,i),o&&this.element.addEventListener(this.name,this,t),this._$AH=t}handleEvent(t){typeof this._$AH=="function"?this._$AH.call(this.options?.host??this.element,t):this._$AH.handleEvent(t)}}class li{constructor(t,a,i){this.element=t,this.type=6,this._$AN=void 0,this._$AM=a,this.options=i}get _$AU(){return this._$AM._$AU}_$AI(t){X(this,t)}}const ci={I:ee},di=_t.litHtmlPolyfillSupport;di?.(mt,ee),(_t.litHtmlVersions??=[]).push("3.3.3");const ui=(e,t,a)=>{const i=a?.renderBefore??t;let r=i._$litPart$;if(r===void 0){const o=a?.renderBefore??null;i._$litPart$=r=new ee(t.insertBefore(ne(),o),o,void 0,a??{})}return r._$AI(e),r};const{I:vi}=ci,Zt=e=>e,hi=e=>e.strings===void 0,Gt=()=>document.createComment(""),ie=(e,t,a)=>{const i=e._$AA.parentNode,r=t===void 0?e._$AB:t._$AA;if(a===void 0){const o=i.insertBefore(Gt(),r),s=i.insertBefore(Gt(),r);a=new vi(o,s,e,e.options)}else{const o=a._$AB.nextSibling,s=a._$AM,l=s!==e;if(l){let d;a._$AQ?.(e),a._$AM=e,a._$AP!==void 0&&(d=e._$AU)!==s._$AU&&a._$AP(d)}if(o!==r||l){let d=a._$AA;for(;d!==o;){const p=Zt(d).nextSibling;Zt(i).insertBefore(d,r),d=p}}}return a},U=(e,t,a=e)=>(e._$AI(t,a),e),bi={},mr=(e,t=bi)=>e._$AH=t,pi=e=>e._$AH,ut=e=>{e._$AR(),e._$AA.remove()};let vt=!1;const Yt=new L.subtle.Watcher(async()=>{vt||(vt=!0,queueMicrotask(()=>{vt=!1;for(const e of Yt.getPending())e.get();Yt.watch()}))});L.State;L.Computed;const m=(e,t)=>new L.State(e,t);const we=globalThis,Et=we.ShadowRoot&&(we.ShadyCSS===void 0||we.ShadyCSS.nativeShadow)&&"adoptedStyleSheets"in Document.prototype&&"replace"in CSSStyleSheet.prototype,Pt=Symbol(),Qt=new WeakMap;let gr=class{constructor(t,a,i){if(this._$cssResult$=!0,i!==Pt)throw Error("CSSResult is not constructable. Use `unsafeCSS` or `css` instead.");this.cssText=t,this.t=a}get styleSheet(){let t=this.o;const a=this.t;if(Et&&t===void 0){const i=a!==void 0&&a.length===1;i&&(t=Qt.get(a)),t===void 0&&((this.o=t=new CSSStyleSheet).replaceSync(this.cssText),i&&Qt.set(a,t))}return t}toString(){return this.cssText}};const fi=e=>new gr(typeof e=="string"?e:e+"",void 0,Pt),h=(e,...t)=>{const a=e.length===1?e[0]:t.reduce((i,r,o)=>i+(s=>{if(s._$cssResult$===!0)return s.cssText;if(typeof s=="number")return s;throw Error("Value passed to 'css' function must be a 'css' function result: "+s+". Use 'unsafeCSS' to pass non-literal values, but take care to ensure page security.")})(r)+e[o+1],e[0]);return new gr(a,e,Pt)},mi=(e,t)=>{if(Et)e.adoptedStyleSheets=t.map(a=>a instanceof CSSStyleSheet?a:a.styleSheet);else for(const a of t){const i=document.createElement("style"),r=we.litNonce;r!==void 0&&i.setAttribute("nonce",r),i.textContent=a.cssText,e.appendChild(i)}},Jt=Et?e=>e:e=>e instanceof CSSStyleSheet?(t=>{let a="";for(const i of t.cssRules)a+=i.cssText;return fi(a)})(e):e;const{is:gi,defineProperty:yi,getOwnPropertyDescriptor:wi,getOwnPropertyNames:xi,getOwnPropertySymbols:$i,getPrototypeOf:ki}=Object,rt=globalThis,Xt=rt.trustedTypes,zi=Xt?Xt.emptyScript:"",Ci=rt.reactiveElementPolyfillSupport,se=(e,t)=>e,ke={toAttribute(e,t){switch(t){case Boolean:e=e?zi:null;break;case Object:case Array:e=e==null?e:JSON.stringify(e)}return e},fromAttribute(e,t){let a=e;switch(t){case Boolean:a=e!==null;break;case Number:a=e===null?null:Number(e);break;case Object:case Array:try{a=JSON.parse(e)}catch{a=null}}return a}},At=(e,t)=>!gi(e,t),er={attribute:!0,type:String,converter:ke,reflect:!1,useDefault:!1,hasChanged:At};Symbol.metadata??=Symbol("metadata"),rt.litPropertyMetadata??=new WeakMap;class Y extends HTMLElement{static addInitializer(t){this._$Ei(),(this.l??=[]).push(t)}static get observedAttributes(){return this.finalize(),this._$Eh&&[...this._$Eh.keys()]}static createProperty(t,a=er){if(a.state&&(a.attribute=!1),this._$Ei(),this.prototype.hasOwnProperty(t)&&((a=Object.create(a)).wrapped=!0),this.elementProperties.set(t,a),!a.noAccessor){const i=Symbol(),r=this.getPropertyDescriptor(t,i,a);r!==void 0&&yi(this.prototype,t,r)}}static getPropertyDescriptor(t,a,i){const{get:r,set:o}=wi(this.prototype,t)??{get(){return this[a]},set(s){this[a]=s}};return{get:r,set(s){const l=r?.call(this);o?.call(this,s),this.requestUpdate(t,l,i)},configurable:!0,enumerable:!0}}static getPropertyOptions(t){return this.elementProperties.get(t)??er}static _$Ei(){if(this.hasOwnProperty(se("elementProperties")))return;const t=ki(this);t.finalize(),t.l!==void 0&&(this.l=[...t.l]),this.elementProperties=new Map(t.elementProperties)}static finalize(){if(this.hasOwnProperty(se("finalized")))return;if(this.finalized=!0,this._$Ei(),this.hasOwnProperty(se("properties"))){const a=this.properties,i=[...xi(a),...$i(a)];for(const r of i)this.createProperty(r,a[r])}const t=this[Symbol.metadata];if(t!==null){const a=litPropertyMetadata.get(t);if(a!==void 0)for(const[i,r]of a)this.elementProperties.set(i,r)}this._$Eh=new Map;for(const[a,i]of this.elementProperties){const r=this._$Eu(a,i);r!==void 0&&this._$Eh.set(r,a)}this.elementStyles=this.finalizeStyles(this.styles)}static finalizeStyles(t){const a=[];if(Array.isArray(t)){const i=new Set(t.flat(1/0).reverse());for(const r of i)a.unshift(Jt(r))}else t!==void 0&&a.push(Jt(t));return a}static _$Eu(t,a){const i=a.attribute;return i===!1?void 0:typeof i=="string"?i:typeof t=="string"?t.toLowerCase():void 0}constructor(){super(),this._$Ep=void 0,this.isUpdatePending=!1,this.hasUpdated=!1,this._$Em=null,this._$Ev()}_$Ev(){this._$ES=new Promise(t=>this.enableUpdating=t),this._$AL=new Map,this._$E_(),this.requestUpdate(),this.constructor.l?.forEach(t=>t(this))}addController(t){(this._$EO??=new Set).add(t),this.renderRoot!==void 0&&this.isConnected&&t.hostConnected?.()}removeController(t){this._$EO?.delete(t)}_$E_(){const t=new Map,a=this.constructor.elementProperties;for(const i of a.keys())this.hasOwnProperty(i)&&(t.set(i,this[i]),delete this[i]);t.size>0&&(this._$Ep=t)}createRenderRoot(){const t=this.shadowRoot??this.attachShadow(this.constructor.shadowRootOptions);return mi(t,this.constructor.elementStyles),t}connectedCallback(){this.renderRoot??=this.createRenderRoot(),this.enableUpdating(!0),this._$EO?.forEach(t=>t.hostConnected?.())}enableUpdating(t){}disconnectedCallback(){this._$EO?.forEach(t=>t.hostDisconnected?.())}attributeChangedCallback(t,a,i){this._$AK(t,i)}_$ET(t,a){const i=this.constructor.elementProperties.get(t),r=this.constructor._$Eu(t,i);if(r!==void 0&&i.reflect===!0){const o=(i.converter?.toAttribute!==void 0?i.converter:ke).toAttribute(a,i.type);this._$Em=t,o==null?this.removeAttribute(r):this.setAttribute(r,o),this._$Em=null}}_$AK(t,a){const i=this.constructor,r=i._$Eh.get(t);if(r!==void 0&&this._$Em!==r){const o=i.getPropertyOptions(r),s=typeof o.converter=="function"?{fromAttribute:o.converter}:o.converter?.fromAttribute!==void 0?o.converter:ke;this._$Em=r;const l=s.fromAttribute(a,o.type);this[r]=l??this._$Ej?.get(r)??l,this._$Em=null}}requestUpdate(t,a,i,r=!1,o){if(t!==void 0){const s=this.constructor;if(r===!1&&(o=this[t]),i??=s.getPropertyOptions(t),!((i.hasChanged??At)(o,a)||i.useDefault&&i.reflect&&o===this._$Ej?.get(t)&&!this.hasAttribute(s._$Eu(t,i))))return;this.C(t,a,i)}this.isUpdatePending===!1&&(this._$ES=this._$EP())}C(t,a,{useDefault:i,reflect:r,wrapped:o},s){i&&!(this._$Ej??=new Map).has(t)&&(this._$Ej.set(t,s??a??this[t]),o!==!0||s!==void 0)||(this._$AL.has(t)||(this.hasUpdated||i||(a=void 0),this._$AL.set(t,a)),r===!0&&this._$Em!==t&&(this._$Eq??=new Set).add(t))}async _$EP(){this.isUpdatePending=!0;try{await this._$ES}catch(a){Promise.reject(a)}const t=this.scheduleUpdate();return t!=null&&await t,!this.isUpdatePending}scheduleUpdate(){return this.performUpdate()}performUpdate(){if(!this.isUpdatePending)return;if(!this.hasUpdated){if(this.renderRoot??=this.createRenderRoot(),this._$Ep){for(const[r,o]of this._$Ep)this[r]=o;this._$Ep=void 0}const i=this.constructor.elementProperties;if(i.size>0)for(const[r,o]of i){const{wrapped:s}=o,l=this[r];s!==!0||this._$AL.has(r)||l===void 0||this.C(r,void 0,o,l)}}let t=!1;const a=this._$AL;try{t=this.shouldUpdate(a),t?(this.willUpdate(a),this._$EO?.forEach(i=>i.hostUpdate?.()),this.update(a)):this._$EM()}catch(i){throw t=!1,this._$EM(),i}t&&this._$AE(a)}willUpdate(t){}_$AE(t){this._$EO?.forEach(a=>a.hostUpdated?.()),this.hasUpdated||(this.hasUpdated=!0,this.firstUpdated(t)),this.updated(t)}_$EM(){this._$AL=new Map,this.isUpdatePending=!1}get updateComplete(){return this.getUpdateComplete()}getUpdateComplete(){return this._$ES}shouldUpdate(t){return!0}update(t){this._$Eq&&=this._$Eq.forEach(a=>this._$ET(a,this[a])),this._$EM()}updated(t){}firstUpdated(t){}}Y.elementStyles=[],Y.shadowRootOptions={mode:"open"},Y[se("elementProperties")]=new Map,Y[se("finalized")]=new Map,Ci?.({ReactiveElement:Y}),(rt.reactiveElementVersions??=[]).push("2.1.2");const It=globalThis;let v=class extends Y{constructor(){super(...arguments),this.renderOptions={host:this},this._$Do=void 0}createRenderRoot(){const t=super.createRenderRoot();return this.renderOptions.renderBefore??=t.firstChild,t}update(t){const a=this.render();this.hasUpdated||(this.renderOptions.isConnected=this.isConnected),super.update(t),this._$Do=ui(a,this.renderRoot,this.renderOptions)}connectedCallback(){super.connectedCallback(),this._$Do?.setConnected(!0)}disconnectedCallback(){super.disconnectedCallback(),this._$Do?.setConnected(!1)}render(){return j}};v._$litElement$=!0,v.finalized=!0,It.litElementHydrateSupport?.({LitElement:v});const Si=It.litElementPolyfillSupport;Si?.({LitElement:v});(It.litElementVersions??=[]).push("4.2.2");const b=e=>(t,a)=>{a!==void 0?a.addInitializer(()=>{customElements.define(e,t)}):customElements.define(e,t)};const _i={attribute:!0,type:String,converter:ke,reflect:!1,hasChanged:At},Oi=(e=_i,t,a)=>{const{kind:i,metadata:r}=a;let o=globalThis.litPropertyMetadata.get(r);if(o===void 0&&globalThis.litPropertyMetadata.set(r,o=new Map),i==="setter"&&((e=Object.create(e)).wrapped=!0),o.set(a.name,e),i==="accessor"){const{name:s}=a;return{set(l){const d=t.get.call(this);t.set.call(this,l),this.requestUpdate(s,d,e,!0,l)},init(l){return l!==void 0&&this.C(s,void 0,e,l),l}}}if(i==="setter"){const{name:s}=a;return function(l){const d=this[s];t.call(this,l),this.requestUpdate(s,d,e,!0,l)}}throw Error("Unsupported decorator location: "+i)};function at(e){return(t,a)=>typeof a=="object"?Oi(e,t,a):((i,r,o)=>{const s=r.hasOwnProperty(o);return r.constructor.createProperty(o,i),s?Object.getOwnPropertyDescriptor(r,o):void 0})(e,t,a)}function y(e){return at({...e,state:!0,attribute:!1})}const be=(e,t,a)=>{for(const i of t)if(i[0]===e)return(0,i[1])();return a?.()};function*E(e,t){if(e!==void 0){let a=0;for(const i of e)yield t(i,a++)}}const tr=(e,t,a)=>{const i=new Map;for(let r=t;r<=a;r++)i.set(e[r],r);return i},it=Ct(class extends St{constructor(e){if(super(e),e.type!==F.CHILD)throw Error("repeat() can only be used in text expressions")}dt(e,t,a){let i;a===void 0?a=t:t!==void 0&&(i=t);const r=[],o=[];let s=0;for(const l of e)r[s]=i?i(l,s):s,o[s]=a(l,s),s++;return{values:o,keys:r}}render(e,t,a){return this.dt(e,t,a).values}update(e,[t,a,i]){const r=pi(e),{values:o,keys:s}=this.dt(t,a,i);if(!Array.isArray(r))return this.ut=s,o;const l=this.ut??=[],d=[];let p,k,c=0,C=r.length-1,u=0,S=o.length-1;for(;c<=C&&u<=S;)if(r[c]===null)c++;else if(r[C]===null)C--;else if(l[c]===s[u])d[u]=U(r[c],o[u]),c++,u++;else if(l[C]===s[S])d[S]=U(r[C],o[S]),C--,S--;else if(l[c]===s[S])d[S]=U(r[c],o[S]),ie(e,d[S+1],r[c]),c++,S--;else if(l[C]===s[u])d[u]=U(r[C],o[u]),ie(e,r[c],r[C]),C--,u++;else if(p===void 0&&(p=tr(s,u,S),k=tr(l,c,C)),p.has(l[c]))if(p.has(l[C])){const N=k.get(s[u]),te=N!==void 0?r[N]:null;if(te===null){const re=ie(e,r[c]);U(re,o[u]),d[u]=re}else d[u]=U(te,o[u]),ie(e,r[c],te),r[N]=null;u++}else ut(r[C]),C--;else ut(r[c]),c++;for(;u<=S;){const N=ie(e,d[S+1]);U(N,o[u]),d[u++]=N}for(;c<=C;){const N=r[c++];N!==null&&ut(N)}return this.ut=s,mr(e,d),j}});let yr=class extends Event{constructor(t,a,i,r){super("context-request",{bubbles:!0,composed:!0}),this.context=t,this.contextTarget=a,this.callback=i,this.subscribe=r??!1}};let rr=class{constructor(t,a,i,r){if(this.subscribe=!1,this.provided=!1,this.value=void 0,this.t=(o,s)=>{this.unsubscribe&&(this.unsubscribe!==s&&(this.provided=!1,this.unsubscribe()),this.subscribe||this.unsubscribe()),this.value=o,this.host.requestUpdate(),this.provided&&!this.subscribe||(this.provided=!0,this.callback&&this.callback(o,s)),this.unsubscribe=s},this.host=t,a.context!==void 0){const o=a;this.context=o.context,this.callback=o.callback,this.subscribe=o.subscribe??!1}else this.context=a,this.callback=i,this.subscribe=r??!1;this.host.addController(this)}hostConnected(){this.dispatchRequest()}hostDisconnected(){this.unsubscribe&&(this.unsubscribe(),this.unsubscribe=void 0)}dispatchRequest(){this.host.dispatchEvent(new yr(this.context,this.host,this.t,this.subscribe))}};class Ei{get value(){return this.o}set value(t){this.setValue(t)}setValue(t,a=!1){const i=a||!Object.is(t,this.o);this.o=t,i&&this.updateObservers()}constructor(t){this.subscriptions=new Map,this.updateObservers=()=>{for(const[a,{disposer:i}]of this.subscriptions)a(this.o,i)},t!==void 0&&(this.value=t)}addCallback(t,a,i){if(!i)return void t(this.value);this.subscriptions.has(t)||this.subscriptions.set(t,{disposer:()=>{this.subscriptions.delete(t)},consumerHost:a});const{disposer:r}=this.subscriptions.get(t);t(this.value,r)}clearCallbacks(){this.subscriptions.clear()}}let Pi=class extends Event{constructor(t,a){super("context-provider",{bubbles:!0,composed:!0}),this.context=t,this.contextTarget=a}};class ar extends Ei{constructor(t,a,i){super(a.context!==void 0?a.initialValue:i),this.onContextRequest=r=>{if(r.context!==this.context)return;const o=r.contextTarget??r.composedPath()[0];o!==this.host&&(r.stopPropagation(),this.addCallback(r.callback,o,r.subscribe))},this.onProviderRequest=r=>{if(r.context!==this.context||(r.contextTarget??r.composedPath()[0])===this.host)return;const o=new Set;for(const[s,{consumerHost:l}]of this.subscriptions)o.has(s)||(o.add(s),l.dispatchEvent(new yr(this.context,l,s,!0)));r.stopPropagation()},this.host=t,a.context!==void 0?this.context=a.context:this.context=a,this.attachListeners(),this.host.addController?.(this)}attachListeners(){this.host.addEventListener("context-request",this.onContextRequest),this.host.addEventListener("context-provider",this.onProviderRequest)}hostConnected(){this.host.dispatchEvent(new Pi(this.context,this.host))}}function w({context:e}){return(t,a)=>{const i=new WeakMap;if(typeof a=="object")return{get(){return t.get.call(this)},set(r){return i.get(this).setValue(r),t.set.call(this,r)},init(r){return i.set(this,new ar(this,{context:e,initialValue:r})),r}};{t.constructor.addInitializer((s=>{i.set(s,new ar(s,{context:e}))}));const r=Object.getOwnPropertyDescriptor(t,a);let o;if(r===void 0){const s=new WeakMap;o={get(){return s.get(this)},set(l){i.get(this).setValue(l),s.set(this,l)},configurable:!0,enumerable:!0}}else{const s=r.set;o={...r,set(l){i.get(this).setValue(l),s?.call(this,l)}}}return void Object.defineProperty(t,a,o)}}}function z({context:e,subscribe:t}){return(a,i)=>{typeof i=="object"?i.addInitializer((function(){new rr(this,{context:e,callback:r=>{a.set.call(this,r)},subscribe:t})})):a.constructor.addInitializer((r=>{new rr(r,{context:e,callback:o=>{r[i]=o},subscribe:t})}))}}const O=Ct(class extends St{constructor(e){if(super(e),e.type!==F.ATTRIBUTE||e.name!=="class"||e.strings?.length>2)throw Error("`classMap()` can only be used in the `class` attribute and must be the only part in the attribute.")}render(e){return" "+Object.keys(e).filter(t=>e[t]).join(" ")+" "}update(e,[t]){if(this.st===void 0){this.st=new Set,e.strings!==void 0&&(this.nt=new Set(e.strings.join(" ").split(/\s/).filter(i=>i!=="")));for(const i in t)t[i]&&!this.nt?.has(i)&&this.st.add(i);return this.render(t)}const a=e.element.classList;for(const i of this.st)i in t||(a.remove(i),this.st.delete(i));for(const i in t){const r=!!t[i];r===this.st.has(i)||this.nt?.has(i)||(r?(a.add(i),this.st.add(i)):(a.remove(i),this.st.delete(i)))}return j}});function D(e,t,a){return e?t(e):a?.(e)}var Ai=Object.defineProperty,Ii=Object.getOwnPropertyDescriptor,wr=(e,t,a,i)=>{for(var r=i>1?void 0:i?Ii(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Ai(t,a,r),r};const xr=Symbol("kanban-activity-event-render-service");let ze=class extends $(v){render(){const e=this.service?.activityEvent.get();return e===void 0?n``:n`
		<article class="activity-event">
			<time datetime=${e.time}>${e.timeLabel}</time>
			<span
				aria-hidden="true"
				class=${O({"activity-event-marker":!0,"is-accent":e.tone==="accent","is-warning":e.tone==="warning"})}
			></span>
			<div>
				<h3>${e.summary}</h3>
				<p>${e.detail}</p>
			</div>
		</article>
		`}};ze.styles=h`
	:host {
		display: block;
	}
	.activity-event {
		border-bottom: var(--border-width) solid var(--color-border-subtle);
		display: grid;
		gap: var(--size-6);
		grid-template-columns: var(--size-50) var(--size-4) minmax(var(--size-0), 1fr);
		padding: var(--size-7) var(--size-0);
	}
	:host(:last-child) .activity-event {
		border-bottom: var(--size-0);
	}
	time {
		color: var(--color-text-secondary);
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
		line-height: var(--line-height-ui);
	}
	h3 {
		color: var(--color-text-primary);
		font-size: var(--font-size-body);
		font-weight: var(--font-weight-strong);
		line-height: var(--line-height-ui);
		margin: var(--size-0);
	}
	p {
		color: var(--color-text-secondary);
		font-size: var(--font-size-ui);
		line-height: var(--line-height-body);
		margin: var(--size-2) var(--size-0) var(--size-0);
		overflow-wrap: anywhere;
	}
	.activity-event-marker {
		background: var(--color-text-tertiary);
		border-radius: 50%;
		height: var(--size-4);
		margin-top: var(--size-2);
		width: var(--size-4);
	}
	.activity-event-marker.is-accent {
		background: var(--color-status-success);
	}
	.activity-event-marker.is-warning {
		background: var(--color-accent-warning);
	}
	@media (max-width: 47.5rem) {
		.activity-event {
			grid-template-columns: var(--size-36) var(--size-4) minmax(var(--size-0), 1fr);
		}
	}
	`;wr([z({context:xr,subscribe:!0}),y()],ze.prototype,"service",2);ze=wr([b("kanban-activity-event")],ze);var Ti=Object.defineProperty,Li=Object.getOwnPropertyDescriptor,$r=(e,t,a,i)=>{for(var r=i>1?void 0:i?Li(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Ti(t,a,r),r};const kr=Symbol("kanban-activity-timeline-render-service");let Ce=class extends $(v){renderEntry(e){return n`
		<li class="activity-event">
			<time datetime=${e.time}>${e.timeLabel}</time>
			<span
				aria-hidden="true"
				class=${O({"activity-event-marker":!0,"is-accent":e.tone==="accent","is-warning":e.tone==="warning"})}
			></span>
			<div>
				<h3>${e.summary}</h3>
				<p>${e.detail}</p>
			</div>
		</li>
		`}render(){const e=this.service?.activityTimeline.get();return e===void 0?n``:n`
		${D(e.entries.length>0,()=>n`
			<ol aria-label=${e.label}>
				${it(e.entries,t=>t.id,t=>this.renderEntry(t))}
			</ol>
			`,()=>n`
			<p class="activity-timeline-empty">No activity has been recorded for this initiative.</p>
			`)}
		`}};Ce.styles=h`
	:host {
		display: block;
	}
	ol {
		list-style: none;
		margin: var(--size-0);
		padding: var(--size-2) var(--size-8);
		position: relative;
	}
	ol::before {
		background: var(--color-border-subtle);
		bottom: var(--size-10);
		content: "";
		left: calc(var(--size-8) + var(--size-50) + var(--size-8));
		position: absolute;
		top: var(--size-10);
		width: var(--border-width);
	}
	.activity-event {
		border-bottom: var(--border-width) solid var(--color-border-subtle);
		display: grid;
		gap: var(--size-6);
		grid-template-columns: var(--size-50) var(--size-4) minmax(var(--size-0), 1fr);
		padding: var(--size-7) var(--size-0);
		position: relative;
		z-index: 1;
	}
	.activity-event:last-child {
		border-bottom: var(--size-0);
	}
	time {
		color: var(--color-text-secondary);
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
		line-height: var(--line-height-ui);
	}
	h3 {
		color: var(--color-text-primary);
		font-size: var(--font-size-body);
		font-weight: var(--font-weight-strong);
		line-height: var(--line-height-ui);
		margin: var(--size-0);
	}
	p {
		color: var(--color-text-secondary);
		font-size: var(--font-size-ui);
		line-height: var(--line-height-body);
		margin: var(--size-2) var(--size-0) var(--size-0);
		overflow-wrap: anywhere;
	}
	.activity-event-marker {
		background: var(--color-text-tertiary);
		border-radius: 50%;
		height: var(--size-4);
		margin-top: var(--size-2);
		width: var(--size-4);
	}
	.activity-event-marker.is-accent {
		background: var(--color-status-success);
	}
	.activity-event-marker.is-warning {
		background: var(--color-accent-warning);
	}
	.activity-timeline-empty {
		margin: var(--size-0);
		padding: var(--size-12) var(--size-0);
		text-align: center;
	}
	@media (max-width: 47.5rem) {
		ol::before {
			left: calc(var(--size-8) + var(--size-36) + var(--size-8));
		}
		.activity-event {
			grid-template-columns: var(--size-36) var(--size-4) minmax(var(--size-0), 1fr);
		}
	}
	`;$r([z({context:kr,subscribe:!0}),y()],Ce.prototype,"service",2);Ce=$r([b("kanban-activity-timeline")],Ce);var Di=Object.defineProperty,Ri=Object.getOwnPropertyDescriptor,zr=(e,t,a,i)=>{for(var r=i>1?void 0:i?Ri(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Di(t,a,r),r};const Cr=Symbol("kanban-app-shell-render-service");let Se=class extends $(v){constructor(){super(...arguments),this.handleSidebarCollapse=e=>{const{collapsed:t}=e.detail;typeof t=="boolean"&&this.service?.setSidebarCollapsed(t)},this.handleOpenInitiative=e=>{this.forwardIntent(e,"kanban-app-shell-open-initiative")},this.handleOpenIssue=e=>{this.forwardIntent(e,"kanban-app-shell-open-issue")},this.handleOpenMobileNavigation=e=>{this.service?.openMobileNavigation(),this.forwardIntent(e,"kanban-app-shell-open-mobile-navigation")}}connectedCallback(){super.connectedCallback(),this.addEventListener("kanban-entity-view-open-issue",this.handleOpenIssue),this.addEventListener("kanban-header-open-initiative",this.handleOpenInitiative),this.addEventListener("kanban-header-open-mobile-navigation",this.handleOpenMobileNavigation),this.addEventListener("kanban-sidebar-collapse",this.handleSidebarCollapse)}disconnectedCallback(){this.removeEventListener("kanban-entity-view-open-issue",this.handleOpenIssue),this.removeEventListener("kanban-header-open-initiative",this.handleOpenInitiative),this.removeEventListener("kanban-header-open-mobile-navigation",this.handleOpenMobileNavigation),this.removeEventListener("kanban-sidebar-collapse",this.handleSidebarCollapse),super.disconnectedCallback()}forwardIntent(e,t){e.stopPropagation(),this.dispatchEvent(new CustomEvent(t,{bubbles:!0,composed:!0,detail:e.detail}))}render(){const e=this.service?.appShell.get();return e===void 0?n``:n`
		<section class=${O({"app-shell":!0,"is-sidebar-collapsed":e.sidebarCollapsed})}>
			<slot name="sidebar"></slot>
			<main aria-label=${e.mainLabel}>
				<slot name="header"></slot>
				<slot name="tabs"></slot>
				<slot name="content"></slot>
			</main>
		</section>
		<slot name="mobile-navigation-drawer"></slot>
		`}};Se.styles=h`
	:host {
		display: block;
		min-height: 100vh;
	}
	.app-shell {
		display: grid;
		grid-template-columns: var(--size-150) minmax(var(--size-0), 1fr);
		min-height: 100vh;
		transition: grid-template-columns 180ms ease-out;
	}
	.app-shell.is-sidebar-collapsed {
		grid-template-columns: var(--size-38) minmax(var(--size-0), 1fr);
	}
	main {
		min-width: var(--size-0);
	}
	@media (max-width: 47.5rem) {
		.app-shell {
			grid-template-columns: 1fr;
		}
		::slotted([slot="sidebar"]) {
			display: none;
		}
	}
	`;zr([z({context:Cr,subscribe:!0}),y()],Se.prototype,"service",2);Se=zr([b("kanban-app-shell")],Se);var ji=Object.defineProperty,Ni=Object.getOwnPropertyDescriptor,Sr=(e,t,a,i)=>{for(var r=i>1?void 0:i?Ni(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&ji(t,a,r),r};const _r=Symbol("kanban-board-render-service");let _e=class extends $(v){constructor(){super(...arguments),this.handleCardOpen=e=>{const{cardId:t,columnId:a}=e.detail;typeof t!="string"||typeof a!="string"||(e.stopPropagation(),this.service?.openCard(t),this.dispatchEvent(new CustomEvent("kanban-board-open-card",{bubbles:!0,composed:!0,detail:{cardId:t,columnId:a}})))}}connectedCallback(){super.connectedCallback(),this.addEventListener("kanban-column-open-card",this.handleCardOpen)}disconnectedCallback(){this.removeEventListener("kanban-column-open-card",this.handleCardOpen),super.disconnectedCallback()}render(){const e=this.service?.board.get();return e===void 0?n``:n`
		<section aria-label=${e.label}>
			<slot></slot>
		</section>
		`}};_e.styles=h`
	:host {
		display: block;
		min-width: var(--size-0);
		width: 100%;
	}
	section {
		box-sizing: border-box;
		max-width: 100%;
		overflow-x: auto;
		scrollbar-gutter: stable;
		scrollbar-color: var(--color-border-subtle) var(--color-surface-canvas);
		scrollbar-width: thin;
		padding: var(--size-9) var(--size-16) var(--size-39);
	}
	section::-webkit-scrollbar {
		height: var(--size-3);
	}
	section::-webkit-scrollbar-thumb {
		background: var(--color-border-subtle);
	}
	section::-webkit-scrollbar-track {
		background: var(--color-surface-canvas);
	}
	slot {
		display: grid;
		gap: var(--size-8);
		grid-auto-columns: minmax(var(--size-112), 1fr);
		grid-auto-flow: column;
	}
	@media (max-width: 47.5rem) {
		section {
			padding-left: var(--size-9);
			padding-right: var(--size-9);
		}
	}
	`;Sr([z({context:_r,subscribe:!0}),y()],_e.prototype,"service",2);_e=Sr([b("kanban-board")],_e);var Fi=Object.defineProperty,Ki=Object.getOwnPropertyDescriptor,Or=(e,t,a,i)=>{for(var r=i>1?void 0:i?Ki(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Fi(t,a,r),r};const Er=Symbol("kanban-button-render-service");let Oe=class extends $(v){handleActivate(){this.service?.activate(),this.dispatchEvent(new CustomEvent("kanban-button-activate",{bubbles:!0,composed:!0}))}render(){const e=this.service?.button.get();return e===void 0?n``:n`
		<button
			aria-busy=${String(e.loading)}
			class=${O({"command-button":!0,"is-destructive":e.variant==="destructive","is-primary":e.variant==="primary","is-quiet":e.variant==="quiet","is-secondary":e.variant==="secondary"})}
			?disabled=${e.disabled||e.loading}
			@click=${this.handleActivate}
			type="button"
		>
			${D(e.loading,()=>n`
				<span
					aria-hidden="true"
					class="spinner"
				></span>
				`)}
			<span>${e.label}</span>
		</button>
		`}};Oe.styles=h`
	:host {
		display: inline-block;
	}
	.command-button {
		align-items: center;
		background: var(--color-accent);
		border: var(--border-width) solid transparent;
		border-radius: var(--radius-control);
		color: var(--color-surface-sidebar);
		cursor: pointer;
		display: inline-flex;
		font-family: var(--font-family-ui);
		font-size: var(--font-size-control);
		font-weight: var(--font-weight-heavy);
		gap: var(--size-3);
		justify-content: center;
		line-height: var(--line-height-ui);
		min-height: var(--size-19);
		padding: var(--size-5) var(--size-7);
	}
	.command-button:focus-visible {
		outline: var(--size-1) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}
	.command-button.is-primary:hover {
		background: var(--color-accent-secondary);
	}
	.command-button.is-secondary {
		background: var(--color-surface-panel);
		border-color: var(--color-text-primary);
		color: var(--color-text-primary);
	}
	.command-button.is-secondary:hover {
		background: var(--color-surface-subtle);
	}
	.command-button.is-quiet {
		background: transparent;
		color: var(--color-text-primary);
	}
	.command-button.is-quiet:hover {
		background: var(--color-surface-subtle);
	}
	.command-button.is-destructive {
		background: var(--color-status-blocked-surface);
		border-color: var(--color-status-blocked-border);
		color: var(--color-status-blocked-text);
	}
	.command-button.is-destructive:hover {
		background: var(--color-status-blocked-label);
	}
	.command-button:disabled,
	.command-button:disabled:hover {
		background: var(--color-surface-subtle);
		border-color: var(--color-border-subtle);
		color: var(--color-text-tertiary);
		cursor: not-allowed;
	}
	.spinner {
		animation: spin 700ms linear infinite;
		border: var(--size-1) solid currentColor;
		border-right-color: transparent;
		border-radius: 50%;
		height: var(--size-6);
		width: var(--size-6);
	}
	@keyframes spin {
		to {
			transform: rotate(1turn);
		}
	}
	`;Or([z({context:Er,subscribe:!0}),y()],Oe.prototype,"service",2);Oe=Or([b("kanban-button")],Oe);var Mi=Object.defineProperty,Bi=Object.getOwnPropertyDescriptor,Pr=(e,t,a,i)=>{for(var r=i>1?void 0:i?Bi(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Mi(t,a,r),r};const Ar=Symbol("kanban-breadcrumb-trail-render-service");let Ee=class extends $(v){getAriaCurrent(e,t){return e===t-1?"page":"false"}render(){const e=this.service?.breadcrumbTrail.get();return e===void 0?n``:n`
		<nav
			aria-label=${e.label}
			class="breadcrumb-trail"
		>
			<ol>
				${E(e.items,(t,a)=>n`
				<li aria-current=${this.getAriaCurrent(a,e.items.length)}>${t}</li>
				`)}
			</ol>
		</nav>
		`}};Ee.styles=h`
	:host {
		display: block;
		min-width: var(--size-0);
	}

	.breadcrumb-trail {
		color: var(--color-text-secondary);
		font-family: var(--font-family-ui);
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
		min-width: var(--size-0);
	}

	ol {
		display: flex;
		flex-wrap: wrap;
		gap: var(--size-3);
		list-style: none;
		margin: var(--size-0);
		padding: var(--size-0);
	}

	li {
		align-items: center;
		display: inline-flex;
		min-width: var(--size-0);
	}

	li:not(:last-child)::after {
		color: var(--color-text-tertiary);
		content: "/";
		margin-left: var(--size-3);
	}

	li[aria-current="page"] {
		color: var(--color-text-primary);
		overflow: hidden;
		text-overflow: ellipsis;
		white-space: nowrap;
	}

	@media (max-width: 47.5rem) {
		ol {
			flex-wrap: nowrap;
		}

		li:not(:last-child) {
			display: none;
		}

		li[aria-current="page"] {
			flex: 1;
		}

		li[aria-current="page"]::before {
			color: var(--color-text-tertiary);
			content: "... /";
			margin-right: var(--size-3);
		}
	}
	`;Pr([z({context:Ar,subscribe:!0}),y()],Ee.prototype,"service",2);Ee=Pr([b("kanban-breadcrumb-trail")],Ee);var Ui=Object.defineProperty,qi=Object.getOwnPropertyDescriptor,Ir=(e,t,a,i)=>{for(var r=i>1?void 0:i?qi(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Ui(t,a,r),r};const Tt=Symbol("kanban-card-render-service");let Pe=class extends $(v){getCountLabel(e,t){return`${e} ${t}${e===1?"":"s"}`}handleOpenCard(){const e=this.service?.card.get();e!==void 0&&(this.service?.openCard(e.id),this.dispatchEvent(new CustomEvent("kanban-card-open",{bubbles:!0,composed:!0,detail:{cardId:e.id}})))}render(){const e=this.service?.card.get();return e===void 0?n``:n`
		<button
			@click=${this.handleOpenCard}
			aria-label=${`Open ${e.reference}: ${e.title}`}
			class=${O({"is-blocked":e.isBlocked,card:!0})}
			type="button"
		>
			${D(e.isBlocked,()=>n`<span class="blocked-label">Waiting on daemon</span>`)}
			<h3>${e.title}</h3>
			<div class="metadata-header">
				<span class="reference">${e.reference}</span>
				<div class="badges">
					<span class=${O({"is-blocked":e.status.variant==="blocked","is-default":e.status.variant==="default","status-badge":!0})}>
						${e.status.label}
					</span>
					<span class=${O({"is-high":e.priority.variant==="high","is-low":e.priority.variant==="low","is-medium":e.priority.variant==="medium","priority-badge":!0})}>
						${e.priority.label}
					</span>
				</div>
			</div>
			<dl>
				<div>
					<dt>Owner</dt>
					<dd>${e.owner}</dd>
				</div>
				<div>
					<dt>Due</dt>
					<dd class=${O({"is-overdue":e.due.overdue})}>${e.due.label}</dd>
				</div>
				<div>
					<dt>Blockers</dt>
					<dd class=${O({"is-blocked":e.blockerCount>0})}>${this.getCountLabel(e.blockerCount,"blocker")}</dd>
				</div>
				<div>
					<dt>Relationships</dt>
					<dd>${this.getCountLabel(e.relationshipCount,"relationship")}</dd>
				</div>
			</dl>
		</button>
		`}};Pe.styles=h`
	:host {
		display: block;
	}
	button {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		box-shadow: var(--shadow-card);
		color: var(--color-text-primary);
		cursor: pointer;
		display: grid;
		font: inherit;
		gap: var(--size-5);
		padding: var(--size-7);
		text-align: start;
		width: 100%;
	}
	button:hover,
	button:focus-visible {
		border-color: var(--color-text-primary);
		box-shadow: var(--shadow-card-hover);
		outline: none;
	}
	button.is-blocked {
		background: var(--color-status-blocked-surface);
		border-color: var(--color-status-blocked-border);
	}
	.blocked-label {
		background: var(--color-status-blocked-label);
		color: var(--color-status-blocked-text);
		font-size: var(--font-size-label);
		font-weight: var(--font-weight-heavy);
		justify-self: start;
		padding: var(--size-2) var(--size-3);
		text-transform: uppercase;
	}
	h3 {
		font-family: var(--font-family-display);
		font-size: var(--font-size-card-title);
		font-weight: var(--font-weight-display);
		line-height: var(--line-height-ui);
		margin: var(--size-0);
		overflow-wrap: anywhere;
	}
	.metadata-header,
	.badges {
		align-items: center;
		display: flex;
		gap: var(--size-4);
	}
	.metadata-header {
		justify-content: space-between;
	}
	.reference {
		color: var(--color-text-secondary);
		font-family: var(--font-family-mono);
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
	}
	.badges {
		flex-wrap: wrap;
		justify-content: end;
	}
	.status-badge,
	.priority-badge {
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
		line-height: var(--line-height-ui);
		padding: var(--size-2) var(--size-3);
		white-space: nowrap;
	}
	.status-badge {
		background: var(--color-surface-subtle);
		color: var(--color-text-secondary);
	}
	.status-badge.is-blocked,
	.priority-badge.is-high {
		background: var(--color-status-blocked-surface);
		border-color: var(--color-status-blocked-border);
		color: var(--color-status-blocked-text);
	}
	.priority-badge.is-medium {
		background: var(--color-comment-surface);
		border-color: var(--color-accent-secondary);
		color: var(--color-status-success-text);
	}
	.priority-badge.is-low {
		color: var(--color-text-tertiary);
	}
	dl {
		border-top: var(--border-width) solid var(--color-border-subtle);
		display: grid;
		gap: var(--size-4) var(--size-6);
		grid-template-columns: repeat(2, minmax(var(--size-0), 1fr));
		margin: var(--size-0);
		padding-top: var(--size-5);
	}
	dl div {
		display: grid;
		gap: var(--size-1);
		min-width: var(--size-0);
	}
	dt {
		color: var(--color-text-tertiary);
		font-size: var(--font-size-compact);
		font-weight: var(--font-weight-heavy);
		letter-spacing: var(--letter-spacing-label);
		text-transform: uppercase;
	}
	dd {
		color: var(--color-text-secondary);
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
		margin: var(--size-0);
		overflow: hidden;
		text-overflow: ellipsis;
		white-space: nowrap;
	}
	dd.is-overdue,
	dd.is-blocked {
		color: var(--color-status-blocked-text);
	}
	`;Ir([z({context:Tt,subscribe:!0}),y()],Pe.prototype,"service",2);Pe=Ir([b("kanban-card")],Pe);var Hi=Object.defineProperty,Vi=Object.getOwnPropertyDescriptor,Tr=(e,t,a,i)=>{for(var r=i>1?void 0:i?Vi(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Hi(t,a,r),r};const Lr=Symbol("kanban-card-metadata-render-service");let Ae=class extends $(v){getCountLabel(e,t){return`${e} ${t}${e===1?"":"s"}`}render(){const e=this.service?.cardMetadata.get();return e===void 0?n``:n`
		<section aria-label=${`Metadata for ${e.reference}`}>
			<div class="metadata-header">
				<span class="reference">${e.reference}</span>
				<div class="badges">
					<span
						class=${O({"is-active":e.status.variant==="active","is-blocked":e.status.variant==="blocked","is-default":e.status.variant==="default","is-muted":e.status.variant==="muted","status-badge":!0})}
						role="status"
					>
						${e.status.label}
					</span>
					<span
						class=${O({"is-high":e.priority.variant==="high","is-low":e.priority.variant==="low","is-medium":e.priority.variant==="medium","priority-badge":!0})}
						role="status"
					>
						${e.priority.label}
					</span>
				</div>
			</div>
			<dl>
				<div>
					<dt>Owner</dt>
					<dd>${e.owner}</dd>
				</div>
				<div>
					<dt>Due</dt>
					<dd class=${O({"is-overdue":e.due.overdue})}>${e.due.label}</dd>
				</div>
				<div>
					<dt>Blockers</dt>
					<dd class=${O({"is-blocked":e.blockerCount>0})}>${this.getCountLabel(e.blockerCount,"blocker")}</dd>
				</div>
				<div>
					<dt>Relationships</dt>
					<dd>${this.getCountLabel(e.relationshipCount,"relationship")}</dd>
				</div>
			</dl>
		</section>
		`}};Ae.styles=h`
	:host {
		display: block;
		min-width: var(--size-0);
	}
	section {
		display: grid;
		gap: var(--size-5);
		min-width: var(--size-0);
	}
	.metadata-header {
		align-items: start;
		display: flex;
		gap: var(--size-5);
		justify-content: space-between;
	}
	.reference {
		color: var(--color-text-secondary);
		font-family: var(--font-family-mono);
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
	}
	.badges {
		display: flex;
		flex-wrap: wrap;
		gap: var(--size-2);
		justify-content: end;
	}
	.status-badge,
	.priority-badge {
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		display: inline-flex;
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
		line-height: var(--line-height-ui);
		padding: var(--size-2) var(--size-3);
		white-space: nowrap;
	}
	.status-badge {
		color: var(--color-text-secondary);
	}
	.status-badge.is-active {
		background: var(--color-comment-surface);
		border-color: var(--color-status-success);
		color: var(--color-status-success-text);
	}
	.status-badge.is-blocked {
		background: var(--color-status-blocked-surface);
		border-color: var(--color-status-blocked-border);
		color: var(--color-status-blocked-text);
	}
	.status-badge.is-default {
		background: var(--color-surface-subtle);
	}
	.status-badge.is-muted {
		color: var(--color-text-tertiary);
	}
	.priority-badge {
		color: var(--color-text-secondary);
	}
	.priority-badge.is-high {
		background: var(--color-status-blocked-surface);
		border-color: var(--color-status-blocked-border);
		color: var(--color-status-blocked-text);
	}
	.priority-badge.is-medium {
		background: var(--color-comment-surface);
		border-color: var(--color-accent-secondary);
		color: var(--color-status-success-text);
	}
	.priority-badge.is-low {
		color: var(--color-text-tertiary);
	}
	dl {
		border-top: var(--border-width) solid var(--color-border-subtle);
		display: grid;
		gap: var(--size-4) var(--size-6);
		grid-template-columns: repeat(2, minmax(var(--size-0), 1fr));
		margin: var(--size-0);
		padding-top: var(--size-5);
	}
	dl div {
		display: grid;
		gap: var(--size-1);
		min-width: var(--size-0);
	}
	dt {
		color: var(--color-text-tertiary);
		font-size: var(--font-size-compact);
		font-weight: var(--font-weight-heavy);
		letter-spacing: var(--letter-spacing-label);
		text-transform: uppercase;
	}
	dd {
		color: var(--color-text-secondary);
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
		margin: var(--size-0);
		overflow: hidden;
		text-overflow: ellipsis;
		white-space: nowrap;
	}
	dd.is-overdue,
	dd.is-blocked {
		color: var(--color-status-blocked-text);
	}
	`;Tr([z({context:Lr,subscribe:!0}),y()],Ae.prototype,"service",2);Ae=Tr([b("kanban-card-metadata")],Ae);var Wi=Object.defineProperty,Zi=Object.getOwnPropertyDescriptor,Dr=(e,t,a,i)=>{for(var r=i>1?void 0:i?Zi(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Wi(t,a,r),r};const Lt=Symbol("kanban-column-render-service");let Ie=class extends $(v){constructor(){super(...arguments),this.handleCardOpen=e=>{const t=e.detail.cardId,a=this.service?.column.get();a===void 0||typeof t!="string"||(e.stopPropagation(),this.dispatchEvent(new CustomEvent("kanban-column-open-card",{bubbles:!0,composed:!0,detail:{cardId:t,columnId:a.id}})))}}connectedCallback(){super.connectedCallback(),this.addEventListener("kanban-card-open",this.handleCardOpen)}disconnectedCallback(){this.removeEventListener("kanban-card-open",this.handleCardOpen),super.disconnectedCallback()}getCardCountLabel(e){return`${e} ${e===1?"issue":"issues"}`}render(){const e=this.service?.column.get();return e===void 0?n``:n`
		<section aria-label=${`${e.title} issues`}>
			<header>
				<h2>${e.title}</h2>
				<span>${this.getCardCountLabel(e.cardCount)}</span>
			</header>
			<div class="cards">
				<slot></slot>
			</div>
		</section>
		`}};Ie.styles=h`
	:host {
		display: block;
		min-width: var(--size-112);
	}
	section {
		min-width: var(--size-112);
	}
	header {
		align-items: center;
		display: flex;
		justify-content: space-between;
	}
	h2,
	span {
		margin: var(--size-0);
	}
	h2 {
		color: var(--color-text-primary);
		font-family: var(--font-family-display);
		font-size: var(--font-size-control);
		font-weight: var(--font-weight-display);
	}
	span {
		color: var(--color-text-secondary);
		font-family: var(--font-family-mono);
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
	}
	.cards {
		display: grid;
		gap: var(--size-5);
		padding-top: var(--size-6);
	}
	`;Dr([z({context:Lt,subscribe:!0}),y()],Ie.prototype,"service",2);Ie=Dr([b("kanban-column")],Ie);var Gi=Object.defineProperty,Yi=Object.getOwnPropertyDescriptor,Rr=(e,t,a,i)=>{for(var r=i>1?void 0:i?Yi(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Gi(t,a,r),r};const jr=Symbol("kanban-comment-composer-render-service");let W=class extends $(v){constructor(){super(),W.composerCount+=1,this.inputId=`comment-message-${W.composerCount}`}handleInput(e){const t=e.currentTarget.value;this.service?.setMessage(t),this.dispatchEvent(new CustomEvent("kanban-comment-message-change",{bubbles:!0,composed:!0,detail:{message:t}}))}handleSubmit(e){e.preventDefault();const t=this.service?.commentComposer.get(),a=new FormData(e.currentTarget).get("message");if(t===void 0||t.isPosting||typeof a!="string"||a.trim()==="")return;const i={message:a.trim()};this.service?.postComment(i.message),this.dispatchEvent(new CustomEvent("kanban-comment-post",{bubbles:!0,composed:!0,detail:i}))}render(){const e=this.service?.commentComposer.get();if(e===void 0)return n``;const t=e.isPosting||e.message.trim()==="";return n`
		<form
			aria-busy=${String(e.isPosting)}
			class="comment-composer"
			@submit=${this.handleSubmit}
		>
			<label
				class="comment-composer-label"
				for=${this.inputId}
			>
				New comment
			</label>
			<textarea
				?disabled=${e.isPosting}
				id=${this.inputId}
				name="message"
				placeholder=${e.placeholder}
				rows="3"
				.value=${e.message}
				@input=${this.handleInput}
			></textarea>
			<div class="comment-composer-actions">
				<span>Comments are visible to project members.</span>
				<button
					?disabled=${t}
					type="submit"
				>
					${e.postLabel}
				</button>
			</div>
		</form>
		`}};W.composerCount=0;W.styles=h`
	:host {
		display: block;
	}
	.comment-composer {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-panel);
		display: grid;
		gap: var(--size-5);
		padding: var(--size-6);
	}
	.comment-composer-label {
		clip: rect(0 0 0 0);
		height: var(--size-1);
		overflow: hidden;
		position: absolute;
		white-space: nowrap;
		width: var(--size-1);
	}
	.comment-composer textarea {
		background: var(--color-surface-canvas);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		color: var(--color-text-primary);
		font: inherit;
		font-size: var(--font-size-body);
		line-height: var(--line-height-body);
		min-height: var(--size-38);
		padding: var(--size-5);
		resize: vertical;
		width: 100%;
	}
	.comment-composer textarea::placeholder {
		color: var(--color-text-tertiary);
	}
	.comment-composer textarea:focus-visible,
	.comment-composer button:focus-visible {
		outline: var(--size-2) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}
	.comment-composer-actions {
		align-items: center;
		color: var(--color-text-secondary);
		display: flex;
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
		gap: var(--size-5);
		justify-content: space-between;
	}
	.comment-composer button {
		background: var(--color-text-primary);
		border: var(--border-width) solid var(--color-text-primary);
		border-radius: var(--radius-control);
		color: var(--color-surface-panel);
		cursor: pointer;
		font: inherit;
		font-size: var(--font-size-control);
		font-weight: var(--font-weight-heavy);
		min-height: var(--size-19);
		padding: var(--size-5) var(--size-7);
	}
	.comment-composer button:hover:not(:disabled) {
		background: var(--color-surface-sidebar);
	}
	.comment-composer button:disabled {
		background: var(--color-surface-subtle);
		border-color: var(--color-border-subtle);
		color: var(--color-text-tertiary);
		cursor: not-allowed;
	}
	@media (max-width: 31.25rem) {
		.comment-composer-actions {
			align-items: stretch;
			flex-direction: column;
		}
		.comment-composer button {
			width: 100%;
		}
	}
	`;Rr([z({context:jr,subscribe:!0}),y()],W.prototype,"service",2);W=Rr([b("kanban-comment-composer")],W);var Qi=Object.defineProperty,Ji=Object.getOwnPropertyDescriptor,Dt=(e,t,a,i)=>{for(var r=i>1?void 0:i?Ji(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Qi(t,a,r),r};const Nr=Symbol("kanban-comment-render-service");let ce=class extends $(v){constructor(){super(...arguments),this.isEditing=!1}handleCancelEdit(){this.isEditing=!1}handleDeleteComment(){const e=this.service?.comment.get();e!==void 0&&(this.service?.deleteComment(e.id),this.dispatchEvent(new CustomEvent("kanban-comment-delete",{bubbles:!0,composed:!0,detail:{commentId:e.id}})))}async handleEditComment(){this.isEditing=!0,await this.updateComplete,this.renderRoot.querySelector("textarea")?.focus()}handleSubmitEdit(e){e.preventDefault();const t=e.currentTarget,a=new FormData(t).get("message"),i=this.service,r=i?.comment.get();if(i===void 0||r===void 0||typeof a!="string"||a.trim()==="")return;const o={commentId:r.id,message:a.trim()};i.editComment(o),this.dispatchEvent(new CustomEvent("kanban-comment-edit",{bubbles:!0,composed:!0,detail:o})),this.isEditing=!1}render(){const e=this.service?.comment.get();return e===void 0?n``:n`
		<article>
			<header>
				<strong>${e.author}</strong>
				<div class="metadata">
					<time datetime=${e.publishedAt}>${e.publishedLabel}</time>
					${D(e.canEdit,()=>n`
						<div class="actions">
							<button
								@click=${this.handleEditComment}
								type="button"
							>
								Edit
							</button>
							<button
								@click=${this.handleDeleteComment}
								type="button"
							>
								Delete
							</button>
						</div>
						`)}
				</div>
			</header>
			${D(this.isEditing,()=>n`
				<form @submit=${this.handleSubmitEdit}>
					<label for="comment-message">Edit comment</label>
					<textarea
						id="comment-message"
						name="message"
						rows="3"
					>${e.message}</textarea>
					<div class="editor-actions">
						<button
							@click=${this.handleCancelEdit}
							type="button"
						>
							Cancel
						</button>
						<button type="submit">Publish edit</button>
					</div>
				</form>
				`,()=>n`<p>${e.message}</p>`)}
		</article>
		`}};ce.styles=h`
	:host {
		display: block;
	}

	article {
		background: var(--color-comment-surface);
		border-left: var(--size-1) solid var(--color-accent-secondary);
		padding: var(--size-6);
	}

	header,
	.metadata,
	.actions,
	.editor-actions {
		align-items: center;
		display: flex;
		gap: var(--size-4);
	}

	header {
		color: var(--color-text-primary);
		font-size: var(--font-size-control);
		justify-content: space-between;
	}

	time,
	p {
		color: var(--color-text-secondary);
	}

	time {
		font-size: var(--font-size-meta);
		white-space: nowrap;
	}

	p {
		font-size: var(--font-size-ui);
		line-height: var(--line-height-body);
		margin: var(--size-4) var(--size-0) var(--size-0);
		overflow-wrap: anywhere;
	}

	button,
	textarea {
		font: inherit;
	}

	button {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		color: var(--color-text-primary);
		cursor: pointer;
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-heavy);
		padding: var(--size-2) var(--size-4);
	}

	.actions button:last-child {
		border-color: var(--color-status-blocked-border);
		color: var(--color-status-blocked-text);
	}

	.actions button:hover,
	.editor-actions button:hover {
		background: var(--color-surface-subtle);
	}

	button:focus-visible,
	textarea:focus-visible {
		outline: var(--size-2) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}

	form {
		display: grid;
		gap: var(--size-4);
		margin-top: var(--size-4);
	}

	textarea {
		box-sizing: border-box;
		min-height: var(--size-38);
		resize: vertical;
		width: 100%;
	}
	`;Dt([y()],ce.prototype,"isEditing",2);Dt([z({context:Nr,subscribe:!0}),y()],ce.prototype,"service",2);ce=Dt([b("kanban-comment-item")],ce);var Xi=Object.defineProperty,eo=Object.getOwnPropertyDescriptor,Fr=(e,t,a,i)=>{for(var r=i>1?void 0:i?eo(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Xi(t,a,r),r};const Kr=Symbol("kanban-comment-thread-render-service");let Te=class extends $(v){renderComment(e){return n`
		<li>
			<article>
				<header>
					<strong>${e.author}</strong>
					<time datetime=${e.publishedAt}>${e.publishedLabel}</time>
				</header>
				<p>${e.message}</p>
			</article>
		</li>
		`}render(){const e=this.service?.commentThread.get();return e===void 0?n``:n`
		<section>
			${D(e.comments.length>0,()=>n`
				<ol
					aria-label=${e.label}
					aria-live="polite"
				>
					${it(e.comments,t=>t.id,t=>this.renderComment(t))}
				</ol>
				`,()=>n`
				<p class="comment-thread-empty">No comments yet. Start the discussion for this record.</p>
				`)}
		</section>
		`}};Te.styles=h`
	:host {
		display: block;
	}
	section {
		display: grid;
		gap: var(--size-6);
	}
	ol {
		display: grid;
		gap: var(--size-5);
		list-style: none;
		margin: var(--size-0);
		padding: var(--size-0);
	}
	article {
		background: var(--color-comment-surface);
		border-left: var(--size-1) solid var(--color-accent-secondary);
		padding: var(--size-6);
	}
	header {
		align-items: center;
		color: var(--color-text-primary);
		display: flex;
		font-size: var(--font-size-control);
		justify-content: space-between;
	}
	time {
		color: var(--color-text-secondary);
		font-size: var(--font-size-meta);
		white-space: nowrap;
	}
	article p,
	.comment-thread-empty {
		color: var(--color-text-secondary);
		font-size: var(--font-size-body);
		line-height: var(--line-height-body);
		margin: var(--size-4) var(--size-0) var(--size-0);
		overflow-wrap: anywhere;
	}
	.comment-thread-empty {
		border: var(--border-width) dashed var(--color-border-subtle);
		margin: var(--size-0);
		padding: var(--size-12) var(--size-6);
		text-align: center;
	}
	`;Fr([z({context:Kr,subscribe:!0}),y()],Te.prototype,"service",2);Te=Fr([b("kanban-comment-thread")],Te);var to=Object.defineProperty,ro=Object.getOwnPropertyDescriptor,Mr=(e,t,a,i)=>{for(var r=i>1?void 0:i?ro(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&to(t,a,r),r};const Br=Symbol("kanban-entity-table-render-service");let Le=class extends $(v){handleOpenEntity(e){const a=e.currentTarget.dataset.reference;a!==void 0&&(this.service?.openEntity(a),this.dispatchEvent(new CustomEvent("kanban-entity-open",{bubbles:!0,composed:!0,detail:{reference:a}})))}renderCell(e,t){switch(t.id){case"reference":return n`<code>${e.reference}</code>`;case"summary":return n`
				<strong>${e.title}</strong>
				<span class="description">${e.description}</span>
				`;case"scope":return e.scope;case"status":return e.status}}render(){const e=this.service?.entityTable.get();return e===void 0?n``:n`
		<div class="table-wrap">
			<table>
				<caption>${e.caption}</caption>
				<thead>
					<tr>
					${E(e.columns,t=>n`<th scope="col">${t.label}</th>`)}
						<th scope="col">
							<span class="screen-reader-text">Actions</span>
						</th>
					</tr>
				</thead>
				<tbody>
				${E(e.rows,t=>n`
					<tr>
						${E(e.columns,a=>n`<td>${this.renderCell(t,a)}</td>`)}
						<td>
							<button
								aria-label=${`Open ${t.reference}`}
								data-reference=${t.reference}
								@click=${this.handleOpenEntity}
								type="button"
							>
								Open
							</button>
						</td>
					</tr>
				`)}
				</tbody>
			</table>
		</div>
		`}};Le.styles=h`
	:host {
		display: block;
		min-width: var(--size-0);
	}
	.table-wrap {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-panel);
		overflow-x: auto;
	}
	table {
		border-collapse: collapse;
		min-width: var(--size-230);
		width: 100%;
	}
	caption,
	.screen-reader-text {
		height: var(--size-1);
		overflow: hidden;
		position: absolute;
		white-space: nowrap;
		width: var(--size-1);
	}
	caption {
		clip: rect(var(--size-0), var(--size-0), var(--size-0), var(--size-0));
	}
	th,
	td {
		border-bottom: var(--border-width) solid var(--color-border-subtle);
		padding: var(--size-5) var(--size-8);
		text-align: left;
		vertical-align: middle;
	}
	th {
		color: var(--color-text-secondary);
		font-size: var(--font-size-label);
		font-weight: var(--font-weight-heavy);
		letter-spacing: var(--letter-spacing-label);
		text-transform: uppercase;
	}
	tbody tr:last-child td {
		border-bottom: var(--size-0);
	}
	td:first-child {
		width: var(--size-36);
	}
	td:nth-child(3) {
		width: var(--size-41);
	}
	td:last-child {
		width: var(--size-41);
	}
	code,
	.description,
	td:nth-child(3),
	td:nth-child(4) {
		color: var(--color-text-secondary);
	}
	code {
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
	}
	strong,
	.description {
		display: block;
	}
	strong {
		color: var(--color-text-primary);
		font-size: var(--font-size-body);
		font-weight: var(--font-weight-strong);
		line-height: var(--line-height-ui);
	}
	.description {
		font-size: var(--font-size-ui);
		line-height: var(--line-height-body);
		margin-top: var(--size-2);
	}
	button {
		background: transparent;
		border: var(--size-0);
		color: var(--color-text-primary);
		cursor: pointer;
		font: inherit;
		font-size: var(--font-size-ui);
		font-weight: var(--font-weight-strong);
		padding: var(--size-2);
		text-decoration: underline;
	}
	button:hover {
		color: var(--color-status-success-text);
	}
	button:focus-visible {
		outline: var(--border-width) solid var(--color-status-success);
		outline-offset: var(--size-1);
	}
	`;Mr([z({context:Br,subscribe:!0}),y()],Le.prototype,"service",2);Le=Mr([b("kanban-entity-table")],Le);var ao=Object.defineProperty,io=Object.getOwnPropertyDescriptor,Ur=(e,t,a,i)=>{for(var r=i>1?void 0:i?io(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&ao(t,a,r),r};const qr=Symbol("kanban-entity-view-render-service");let De=class extends $(v){handleActivate(){this.service?.activate(),this.dispatchEvent(new CustomEvent("kanban-entity-view-activate",{bubbles:!0,composed:!0}))}render(){const e=this.service?.entityView.get();return e===void 0?n``:n`
		<section aria-label=${`${e.label} view`}>
			<header>
				<div>
					<span class="type-label">${e.label}</span>
					<h2>${e.title}</h2>
					<p>${e.description}</p>
				</div>
				<button
					@click=${this.handleActivate}
					type="button"
				>
					${e.actionLabel}
				</button>
			</header>
			<slot></slot>
		</section>
		`}};De.styles=h`
	:host {
		display: block;
	}
	section {
		padding: var(--size-12) var(--size-16) var(--size-16);
	}
	header {
		align-items: flex-start;
		display: flex;
		gap: var(--size-10);
		justify-content: space-between;
		margin-bottom: var(--size-10);
	}
	.type-label {
		color: var(--color-text-secondary);
		font-size: var(--font-size-label);
		font-weight: var(--font-weight-heavy);
		letter-spacing: var(--letter-spacing-label);
		text-transform: uppercase;
	}
	h2 {
		color: var(--color-text-primary);
		font-family: var(--font-family-display);
		font-size: var(--font-size-title);
		font-weight: var(--font-weight-display);
		line-height: var(--line-height-tight);
		margin: var(--size-2) var(--size-0);
	}
	p {
		color: var(--color-text-secondary);
		font-size: var(--font-size-body);
		line-height: var(--line-height-body);
		margin: var(--size-0);
		max-width: 64ch;
	}
	button {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		color: var(--color-text-primary);
		cursor: pointer;
		flex: 0 0 auto;
		font-family: var(--font-family-ui);
		font-size: var(--font-size-control);
		font-weight: var(--font-weight-strong);
		padding: var(--size-5) var(--size-6);
	}
	button:focus-visible {
		outline: var(--size-2) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}
	@media (max-width: 47.5rem) {
		section {
			padding: var(--size-9);
		}
		header {
			display: grid;
		}
		button {
			justify-self: start;
		}
	}
	`;Ur([z({context:qr,subscribe:!0}),y()],De.prototype,"service",2);De=Ur([b("kanban-entity-view")],De);var oo=Object.defineProperty,so=Object.getOwnPropertyDescriptor,Hr=(e,t,a,i)=>{for(var r=i>1?void 0:i?so(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&oo(t,a,r),r};const Vr=Symbol("kanban-field-display-render-service");let Re=class extends $(v){render(){const e=this.service?.fieldDisplay.get();return e===void 0?n``:n`
		<dl class=${O({"field-display":!0,"is-multiline":e.multiline})}>
			<dt>${e.label}</dt>
			<dd>${e.value}</dd>
		</dl>
		`}};Re.styles=h`
	:host {
		display: block;
	}
	.field-display {
		margin: var(--size-0);
	}
	dt {
		color: var(--color-text-secondary);
		font-size: var(--font-size-label);
		font-weight: var(--font-weight-heavy);
		letter-spacing: var(--letter-spacing-label);
		margin-bottom: var(--size-4);
		text-transform: uppercase;
	}
	dd {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		color: var(--color-text-primary);
		font-family: var(--font-family-display);
		font-size: var(--font-size-field);
		font-weight: var(--font-weight-display);
		line-height: var(--line-height-body);
		margin: var(--size-0);
		overflow-wrap: anywhere;
		padding: var(--size-5) var(--size-6);
	}
	.is-multiline dd {
		font-family: var(--font-family-ui);
		font-size: var(--font-size-body);
		font-weight: var(--font-weight-regular);
		min-height: var(--size-50);
		white-space: pre-wrap;
	}
	`;Hr([z({context:Vr,subscribe:!0}),y()],Re.prototype,"service",2);Re=Hr([b("kanban-field-display")],Re);var no=Object.defineProperty,lo=Object.getOwnPropertyDescriptor,Wr=(e,t,a,i)=>{for(var r=i>1?void 0:i?lo(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&no(t,a,r),r};const Zr=Symbol("kanban-field-editor-render-service");let co=0,je=class extends $(v){constructor(){super(),this.controlId=`field-editor-${++co}`}handleChange(e){const t=e.currentTarget,a=this.service?.fieldEditor.get();if(a===void 0||a.disabled)return;const i={name:a.name,value:t.value};this.service?.setFieldValue(i.value),this.dispatchEvent(new CustomEvent("kanban-field-editor-change",{bubbles:!0,composed:!0,detail:i}))}renderControl(e){return be(e.kind,[["description",()=>n`
			<textarea
				?disabled=${e.disabled}
				id=${this.controlId}
				name=${e.name}
				placeholder=${e.placeholder}
				?required=${e.required}
				rows="5"
				.value=${e.value}
				@change=${this.handleChange}
			></textarea>
			`],["select",()=>n`
			<select
				?disabled=${e.disabled}
				id=${this.controlId}
				name=${e.name}
				?required=${e.required}
				.value=${e.value}
				@change=${this.handleChange}
			>
				${E(e.options??[],t=>n`
				<option
					.selected=${t.value===e.value}
					value=${t.value}
				>
					${t.label}
				</option>
				`)}
			</select>
			`]],()=>n`
		<input
			?disabled=${e.disabled}
			id=${this.controlId}
			name=${e.name}
			placeholder=${e.placeholder}
			?required=${e.required}
			type="text"
			.value=${e.value}
			@change=${this.handleChange}
		>
		`)}render(){const e=this.service?.fieldEditor.get();return e===void 0?n``:n`
		<div class=${`field-editor field-editor--${e.kind}`}>
			<label for=${this.controlId}>${e.label}</label>
			${this.renderControl(e)}
		</div>
		`}};je.styles=h`
	:host {
		display: block;
	}
	.field-editor {
		display: grid;
		gap: var(--size-4);
	}
	.field-editor label {
		color: var(--color-text-secondary);
		font-size: var(--font-size-label);
		font-weight: var(--font-weight-heavy);
		letter-spacing: var(--letter-spacing-label);
		text-transform: uppercase;
	}
	.field-editor input,
	.field-editor select,
	.field-editor textarea {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		color: var(--color-text-primary);
		font: inherit;
		line-height: var(--line-height-body);
		padding: var(--size-5) var(--size-6);
		width: 100%;
	}
	.field-editor input {
		font-family: var(--font-family-display);
		font-size: var(--font-size-field);
		font-weight: var(--font-weight-display);
	}
	.field-editor select {
		cursor: pointer;
		font-size: var(--font-size-control);
		font-weight: var(--font-weight-strong);
		min-height: var(--size-19);
	}
	.field-editor textarea {
		font-size: var(--font-size-body);
		min-height: var(--size-60);
		resize: vertical;
	}
	.field-editor input:hover,
	.field-editor select:hover,
	.field-editor textarea:hover {
		border-color: var(--color-text-primary);
	}
	.field-editor input:focus-visible,
	.field-editor select:focus-visible,
	.field-editor textarea:focus-visible {
		outline: var(--size-2) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}
	.field-editor input:disabled,
	.field-editor select:disabled,
	.field-editor textarea:disabled {
		background: var(--color-surface-subtle);
		color: var(--color-text-tertiary);
		cursor: not-allowed;
	}
	`;Wr([z({context:Zr,subscribe:!0}),y()],je.prototype,"service",2);je=Wr([b("kanban-field-editor")],je);var uo=Object.defineProperty,vo=Object.getOwnPropertyDescriptor,Gr=(e,t,a,i)=>{for(var r=i>1?void 0:i?vo(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&uo(t,a,r),r};const Yr=Symbol("kanban-icon-button-render-service");let Ne=class extends $(v){handleActivate(){this.service?.activate(),this.dispatchEvent(new CustomEvent("kanban-icon-button-activate",{bubbles:!0,composed:!0}))}renderIcon(e){return be(e,[["close",()=>n`×`],["create",()=>n`+`],["collapse",()=>n`‹`],["overflow",()=>n`…`]])}render(){const e=this.service?.iconButton.get();return e===void 0?n``:n`
		<button
			aria-busy=${String(e.loading)}
			aria-label=${e.label}
			class=${O({"icon-button":!0,"is-loading":e.loading})}
			?disabled=${e.disabled||e.loading}
			@click=${this.handleActivate}
			title=${e.label}
			type="button"
		>
			<span aria-hidden="true">
				${D(e.loading,()=>P,()=>this.renderIcon(e.action))}
			</span>
		</button>
		`}};Ne.styles=h`
	:host {
		display: inline-block;
	}
	.icon-button {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		color: var(--color-text-primary);
		cursor: pointer;
		display: inline-grid;
		height: var(--size-16);
		place-items: center;
		width: var(--size-16);
	}
	.icon-button:hover {
		background: var(--color-surface-subtle);
		border-color: var(--color-text-primary);
	}
	.icon-button:focus-visible {
		outline: var(--size-1) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}
	.icon-button:disabled {
		background: var(--color-surface-subtle);
		border-color: var(--color-border-subtle);
		color: var(--color-text-tertiary);
		cursor: not-allowed;
	}
	.icon-button > span {
		font-size: var(--font-size-icon-large);
		font-weight: var(--font-weight-medium);
		line-height: 1;
	}
	.icon-button.is-loading > span {
		animation: icon-button-spin .7s linear infinite;
		border: var(--size-1) solid var(--color-text-tertiary);
		border-radius: 50%;
		border-right-color: transparent;
		font-size: var(--size-0);
		height: var(--size-7);
		width: var(--size-7);
	}
	@keyframes icon-button-spin {
		to {
			transform: rotate(1turn);
		}
	}
	`;Gr([z({context:Yr,subscribe:!0}),y()],Ne.prototype,"service",2);Ne=Gr([b("kanban-icon-button")],Ne);var ho=Object.defineProperty,bo=Object.getOwnPropertyDescriptor,Qr=(e,t,a,i)=>{for(var r=i>1?void 0:i?bo(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&ho(t,a,r),r};const Jr=Symbol("kanban-issue-overlay-render-service");let Fe=class extends $(v){constructor(){super(...arguments),this.handleDocumentKeyDown=e=>{this.handleKeyDown(e)}}connectedCallback(){super.connectedCallback(),document.addEventListener("keydown",this.handleDocumentKeyDown)}disconnectedCallback(){document.removeEventListener("keydown",this.handleDocumentKeyDown),super.disconnectedCallback()}handleClose(){const e=this.service?.issueOverlay.get();e===void 0||!e.open||(this.service?.close(),this.dispatchEvent(new CustomEvent("kanban-issue-overlay-close",{bubbles:!0,composed:!0})))}handleKeyDown(e){e.key==="Escape"&&(e.preventDefault(),this.handleClose())}render(){const e=this.service?.issueOverlay.get();return e===void 0?n``:n`
		<div
			?hidden=${!e.open}
			class="overlay-shell"
		>
			<div
				aria-hidden="true"
				class="scrim"
				@click=${this.handleClose}
			></div>
			<aside
				aria-label=${e.label}
				aria-modal="true"
				class="issue-overlay"
				role="dialog"
				tabindex="-1"
			>
				<header>
					<div class="issue-heading">
						<span class="reference">${e.reference}</span>
						<h2>${e.title}</h2>
					</div>
					<button
						aria-label=${`Close ${e.label}`}
						@click=${this.handleClose}
						type="button"
					>
						<span aria-hidden="true">×</span>
					</button>
				</header>
				<div class="metadata">
					<span>${e.detail}</span>
					<slot name="metadata"></slot>
				</div>
				<div class="content">
					<slot></slot>
				</div>
			</aside>
		</div>
		`}};Fe.styles=h`
	:host {
		display: block;
	}
	.overlay-shell {
		inset: var(--size-0);
		position: fixed;
		z-index: 2;
	}
	.scrim {
		background: var(--color-overlay-scrim);
		inset: var(--size-0);
		position: absolute;
	}
	.issue-overlay {
		background: var(--color-surface-canvas);
		border-left: var(--border-width) solid var(--color-border-subtle);
		box-shadow: var(--shadow-overlay);
		box-sizing: border-box;
		display: flex;
		flex-direction: column;
		height: 100%;
		inset: var(--size-0) var(--size-0) auto auto;
		max-width: 100%;
		position: absolute;
		width: var(--size-310);
	}
	header {
		align-items: flex-start;
		border-bottom: var(--border-width) solid var(--color-border-subtle);
		display: flex;
		gap: var(--size-8);
		justify-content: space-between;
		padding: var(--size-11) var(--size-12) var(--size-9);
	}
	.issue-heading {
		display: grid;
		gap: var(--size-2);
	}
	.reference,
	.metadata {
		color: var(--color-text-secondary);
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
	}
	h2 {
		color: var(--color-text-primary);
		font-family: var(--font-family-display);
		font-size: var(--font-size-title);
		font-weight: var(--font-weight-display);
		line-height: var(--line-height-tight);
		margin: var(--size-0);
		overflow-wrap: anywhere;
	}
	button {
		align-items: center;
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		color: var(--color-text-primary);
		cursor: pointer;
		display: inline-flex;
		font: inherit;
		font-size: var(--font-size-icon);
		height: var(--size-14);
		justify-content: center;
		padding: var(--size-0);
		width: var(--size-14);
	}
	button:focus-visible {
		outline: var(--size-2) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}
	.metadata {
		align-items: center;
		border-bottom: var(--border-width) solid var(--color-border-subtle);
		display: flex;
		flex-wrap: wrap;
		gap: var(--size-4);
		padding: var(--size-7) var(--size-12);
	}
	.content {
		flex: 1 1 auto;
		overflow-y: auto;
		padding: var(--size-12);
	}
	@media (max-width: 700px) {
		.issue-overlay {
			width: 100%;
		}
	}
	`;Qr([z({context:Jr,subscribe:!0}),y()],Fe.prototype,"service",2);Fe=Qr([b("kanban-issue-overlay")],Fe);const ir=e=>e??P;const po=Ct(class extends St{constructor(e){if(super(e),e.type!==F.PROPERTY&&e.type!==F.ATTRIBUTE&&e.type!==F.BOOLEAN_ATTRIBUTE)throw Error("The `live` directive is not allowed on child or event bindings");if(!hi(e))throw Error("`live` bindings can only contain a single expression")}render(e){return e}update(e,[t]){if(t===j||t===P)return t;const a=e.element,i=e.name;if(e.type===F.PROPERTY){if(t===a[i])return j}else if(e.type===F.BOOLEAN_ATTRIBUTE){if(!!t===a.hasAttribute(i))return j}else if(e.type===F.ATTRIBUTE&&a.getAttribute(i)===t+"")return j;return mr(e),t}});var fo=Object.defineProperty,mo=Object.getOwnPropertyDescriptor,Xr=(e,t,a,i)=>{for(var r=i>1?void 0:i?mo(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&fo(t,a,r),r};const ea=Symbol("kanban-keyboard-focus-render-service");let Ke=class extends $(v){handleActivate(e){this.service?.activate(e),this.dispatchEvent(new CustomEvent("kanban-keyboard-focus-activate",{bubbles:!0,composed:!0,detail:{controlId:e}}))}handleChange(e,t){this.service?.change(e,t),this.dispatchEvent(new CustomEvent("kanban-keyboard-focus-change",{bubbles:!0,composed:!0,detail:{controlId:e,value:t}}))}handleSelectChange(e){const t=e.currentTarget;this.handleChange(t.dataset.controlId??"",t.value)}handleLinkActivate(e){const t=e.currentTarget;if(t.getAttribute("aria-disabled")==="true"){e.preventDefault();return}this.handleActivate(t.dataset.controlId??"")}getLinkHref(e){if(!e.disabled)return e.href}getDisabledLinkTabIndex(e){if(e)return-1}renderButton(e){return n`
		<button
			class="keyboard-focus-control"
			?disabled=${e.disabled}
			@click=${()=>this.handleActivate(e.id)}
			type="button"
		>
			${e.label}
		</button>
		`}renderLink(e){return n`
		<a
			aria-disabled=${String(e.disabled)}
			class="keyboard-focus-control keyboard-focus-link"
			data-control-id=${e.id}
			href=${ir(this.getLinkHref(e))}
			@click=${this.handleLinkActivate}
			tabindex=${ir(this.getDisabledLinkTabIndex(e.disabled))}
		>
			${e.label}
		</a>
		`}renderSelect(e){return n`
		<label class="keyboard-focus-field">
			${e.label}
			<select
				class="keyboard-focus-control"
				data-control-id=${e.id}
				?disabled=${e.disabled}
				@change=${this.handleSelectChange}
				.value=${po(e.value)}
			>
				${E(e.options,t=>n`
				<option value=${t}>
					${t}
				</option>
				`)}
			</select>
		</label>
		`}renderControl(e){return be(e.kind,[["button",()=>this.renderButton(e)],["link",()=>this.renderLink(e)],["select",()=>this.renderSelect(e)]])}render(){const e=this.service?.keyboardFocus.get();if(e===void 0)return n``;const t="keyboard-focus-title";return n`
		<section
			aria-labelledby=${t}
			class="keyboard-focus-preview"
		>
			<header>
				<span class="type-label">${e.typeLabel}</span>
				<h2 id=${t}>${e.title}</h2>
			</header>
			${D(e.description.length>0,()=>n`
			<p>${e.description}</p>
			`)}
			<div class="keyboard-focus-controls">
				${E(e.controls,a=>this.renderControl(a))}
			</div>
		</section>
		`}};Ke.styles=h`
	:host {
		display: block;
	}
	.keyboard-focus-preview {
		background: var(--color-surface-canvas);
		border: var(--border-width) solid var(--color-border-preview);
		border-radius: var(--radius-panel);
		display: grid;
		gap: var(--size-7);
		padding: var(--size-12);
	}
	header {
		display: grid;
		gap: var(--size-2);
	}
	.type-label {
		font-family: var(--font-family-ui);
		font-size: var(--font-size-label);
		font-weight: var(--font-weight-heavy);
		letter-spacing: var(--letter-spacing-label);
		text-transform: uppercase;
	}
	h2 {
		color: var(--color-text-primary);
		font-family: var(--font-family-display);
		font-size: var(--font-size-title);
		font-weight: var(--font-weight-display);
		line-height: var(--line-height-tight);
		margin: var(--size-0);
	}
	p {
		color: var(--color-text-secondary);
		font-size: var(--font-size-body);
		line-height: var(--line-height-body);
		margin: var(--size-0);
	}
	.keyboard-focus-controls {
		align-items: end;
		display: flex;
		flex-wrap: wrap;
		gap: var(--size-5);
	}
	.keyboard-focus-control {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-text-primary);
		border-radius: var(--radius-control);
		color: var(--color-text-primary);
		cursor: pointer;
		font-family: var(--font-family-ui);
		font-size: var(--font-size-control);
		font-weight: var(--font-weight-heavy);
		line-height: var(--line-height-ui);
		min-height: var(--size-19);
		padding: var(--size-5) var(--size-7);
		text-decoration: none;
	}
	.keyboard-focus-control:hover:not(:disabled):not([aria-disabled="true"]) {
		background: var(--color-surface-subtle);
	}
	.keyboard-focus-control:focus-visible {
		outline: var(--size-2) solid var(--color-accent-secondary);
		outline-offset: var(--size-2);
	}
	.keyboard-focus-link {
		align-items: center;
		display: inline-flex;
	}
	.keyboard-focus-field {
		color: var(--color-text-secondary);
		display: grid;
		font-size: var(--font-size-label);
		font-weight: var(--font-weight-heavy);
		gap: var(--size-2);
		letter-spacing: var(--letter-spacing-label);
		text-transform: uppercase;
	}
	.keyboard-focus-field select {
		font-weight: var(--font-weight-strong);
		width: 100%;
	}
	.keyboard-focus-control:disabled,
	.keyboard-focus-control[aria-disabled="true"] {
		background: var(--color-surface-subtle);
		border-color: var(--color-border-subtle);
		color: var(--color-text-tertiary);
		cursor: not-allowed;
	}
	@media (max-width: 31.25rem) {
		.keyboard-focus-preview {
			padding: var(--size-8);
		}
		.keyboard-focus-controls {
			align-items: stretch;
			display: grid;
			grid-template-columns: 1fr;
		}
		.keyboard-focus-control {
			width: 100%;
		}
	}
	`;Xr([z({context:ea,subscribe:!0}),y()],Ke.prototype,"service",2);Ke=Xr([b("kanban-keyboard-focus")],Ke);var go=Object.defineProperty,yo=Object.getOwnPropertyDescriptor,ta=(e,t,a,i)=>{for(var r=i>1?void 0:i?yo(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&go(t,a,r),r};const ra=Symbol("kanban-mobile-navigation-drawer-render-service");let Me=class extends $(v){constructor(){super(...arguments),this.handleDocumentKeyDown=e=>{const t=this.service?.mobileNavigationDrawer.get();e.key!=="Escape"||t===void 0||!t.open||(e.preventDefault(),this.handleClose())}}connectedCallback(){super.connectedCallback(),document.addEventListener("keydown",this.handleDocumentKeyDown)}disconnectedCallback(){document.removeEventListener("keydown",this.handleDocumentKeyDown),super.disconnectedCallback()}handleClose(){const e=this.service?.mobileNavigationDrawer.get();e===void 0||!e.open||(this.service?.close(),this.dispatchEvent(new CustomEvent("kanban-mobile-navigation-drawer-close",{bubbles:!0,composed:!0})))}handleSelectItem(e){const t=e.currentTarget.dataset.itemId;t!==void 0&&(this.service?.selectItem(t),this.dispatchEvent(new CustomEvent("kanban-mobile-navigation-drawer-select-item",{bubbles:!0,composed:!0,detail:{itemId:t}})))}handleSelectProject(){this.service?.selectProject(),this.dispatchEvent(new CustomEvent("kanban-mobile-navigation-drawer-select-project",{bubbles:!0,composed:!0}))}render(){const e=this.service?.mobileNavigationDrawer.get();return e===void 0?n``:n`
		<div ?hidden=${!e.open}>
			<button
				aria-label="Close navigation"
				class="scrim"
				@click=${this.handleClose}
				type="button"
			></button>
			<aside
				aria-hidden=${String(!e.open)}
				aria-label=${e.navigationLabel}
				class=${O({"is-open":e.open,"mobile-navigation-drawer":!0})}
				?inert=${!e.open}
			>
				<header>
					<div class="brand">
						<span aria-hidden="true" class="brand-mark">A</span>
						<span>${e.brandLabel}</span>
					</div>
					<button
						aria-label="Close navigation"
						class="close-button"
						@click=${this.handleClose}
						title="Close navigation"
						type="button"
					>
						<span aria-hidden="true">x</span>
					</button>
				</header>
				<div class="project">
					<span class="label">Project</span>
					<button
						@click=${this.handleSelectProject}
						type="button"
					>
						<span>${e.projectLabel}</span>
						<span aria-hidden="true">v</span>
					</button>
				</div>
				<nav aria-label=${e.navigationLabel}>
					${E(e.groups,t=>n`
					<section>
						<h2>${t.label}</h2>
						${E(t.items,a=>n`
						<button
							aria-current=${a.current?"page":"false"}
							class=${O({"is-current":a.current===!0,"navigation-item":!0})}
							data-item-id=${a.id}
							@click=${this.handleSelectItem}
							type="button"
						>
							<span>${a.label}</span>
							<code>${a.reference}</code>
						</button>
						`)}
					</section>
					`)}
				</nav>
			</aside>
		</div>
		`}};Me.styles=h`
	:host {
		display: block;
	}
	.scrim {
		background: var(--color-overlay-scrim);
		border: var(--size-0);
		cursor: pointer;
		inset: var(--size-0);
		position: fixed;
		width: 100%;
		z-index: 39;
	}
	.mobile-navigation-drawer {
		background: var(--color-surface-sidebar);
		box-shadow: var(--shadow-overlay);
		box-sizing: border-box;
		color: var(--color-text-inverse);
		display: grid;
		gap: var(--size-10);
		grid-template-rows: auto auto minmax(var(--size-0), 1fr);
		inset: var(--size-0) auto var(--size-0) var(--size-0);
		padding: var(--size-10);
		position: fixed;
		transform: translateX(-100%);
		transition: transform 180ms ease-out;
		width: min(var(--size-150), calc(100vw - var(--size-26)));
		z-index: 40;
	}
	.mobile-navigation-drawer.is-open {
		transform: translateX(0);
	}
	header,
	.brand,
	.project button,
	.navigation-item {
		align-items: center;
		display: flex;
	}
	header,
	.project button,
	.navigation-item {
		justify-content: space-between;
	}
	header,
	.brand {
		gap: var(--size-5);
	}
	.brand {
		font-size: var(--font-size-brand);
		font-weight: var(--font-weight-heavy);
	}
	.brand-mark {
		background: var(--color-accent);
		border-radius: var(--radius-control);
		color: var(--color-surface-sidebar);
		display: grid;
		height: var(--size-13);
		place-items: center;
		width: var(--size-13);
	}
	.close-button {
		background: transparent;
		border: var(--border-width) solid var(--color-border-sidebar-control);
		border-radius: var(--radius-control);
		color: var(--color-text-inverse);
		cursor: pointer;
		font: inherit;
		font-size: var(--font-size-icon-large);
		height: var(--size-16);
		line-height: var(--line-height-ui);
		padding: var(--size-0);
		width: var(--size-16);
	}
	.project {
		display: grid;
		gap: var(--size-4);
	}
	.label {
		color: var(--color-text-tertiary);
		font-size: var(--font-size-label);
		font-weight: var(--font-weight-heavy);
		letter-spacing: var(--letter-spacing-label);
		text-transform: uppercase;
	}
	.project button {
		background: transparent;
		border: var(--border-width) solid var(--color-border-sidebar-strong);
		border-radius: var(--radius-control);
		color: var(--color-surface-panel);
		cursor: pointer;
		font: inherit;
		font-size: var(--font-size-control);
		font-weight: var(--font-weight-strong);
		min-height: var(--size-18);
		padding: var(--size-0) var(--size-5);
		text-align: left;
		width: 100%;
	}
	nav {
		display: grid;
		align-content: start;
		gap: var(--size-8);
		overflow-y: auto;
	}
	nav section {
		border-top: var(--border-width) solid var(--color-border-sidebar);
		display: grid;
		gap: var(--size-2);
		padding-top: var(--size-6);
	}
	h2 {
		color: var(--color-surface-panel);
		font-size: var(--font-size-ui);
		font-weight: var(--font-weight-strong);
		margin: var(--size-0) var(--size-0) var(--size-2);
	}
	.navigation-item {
		background: transparent;
		border: var(--size-0);
		border-radius: var(--radius-control);
		color: var(--color-text-inverse-muted);
		cursor: pointer;
		font: inherit;
		font-size: var(--font-size-control);
		gap: var(--size-4);
		padding: var(--size-5);
		text-align: left;
	}
	.navigation-item.is-current {
		background: var(--color-surface-sidebar-selected);
		color: var(--color-surface-panel);
	}
	code {
		color: inherit;
		font-size: var(--font-size-label);
	}
	.close-button:hover,
	.project button:hover,
	.navigation-item:hover {
		background: var(--color-surface-sidebar-hover);
	}
	.close-button:focus-visible,
	.project button:focus-visible,
	.navigation-item:focus-visible {
		outline: var(--size-1) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}
	`;ta([z({context:ra,subscribe:!0}),y()],Me.prototype,"service",2);Me=ta([b("kanban-mobile-navigation-drawer")],Me);var wo=Object.defineProperty,xo=Object.getOwnPropertyDescriptor,aa=(e,t,a,i)=>{for(var r=i>1?void 0:i?xo(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&wo(t,a,r),r};const ia=Symbol("kanban-navigation-tree-render-service");let Be=class extends $(v){getToggleLabel(e,t){return`${t?"Collapse":"Expand"} ${e.kind} ${e.label}`}handleSelect(e){const t=e.currentTarget.dataset.nodeId;t!==void 0&&(this.service?.selectNode(t),this.dispatchEvent(new CustomEvent("kanban-navigation-tree-select",{bubbles:!0,composed:!0,detail:{nodeId:t}})))}handleToggle(e){const t=e.currentTarget.dataset.nodeId;t!==void 0&&(this.service?.toggleNode(t),this.dispatchEvent(new CustomEvent("kanban-navigation-tree-toggle",{bubbles:!0,composed:!0,detail:{nodeId:t}})))}isExpanded(e,t){return t.expandedNodeIds.includes(e)}renderChildren(e,t){const a=e.children??[],i=this.isExpanded(e.id,t);return D(a.length>0&&i,()=>n`
			<ul>
				${E(a,r=>this.renderNode(r,t))}
			</ul>
			`)}renderNode(e,t){const a=e.children??[],i=this.isExpanded(e.id,t);return n`
		<li class="navigation-tree-item">
			${D(a.length>0,()=>n`
				<button
					@click=${this.handleToggle}
					aria-expanded=${String(i)}
					aria-label=${this.getToggleLabel(e,i)}
					data-node-id=${e.id}
					type="button"
				>
					<span aria-hidden="true">${i?"-":"+"}</span>
				</button>
				`,()=>n`<span aria-hidden="true" class="navigation-tree-spacer"></span>`)}
			<button
				@click=${this.handleSelect}
				aria-current=${e.current?"page":"false"}
				class=${O({"is-current":e.current===!0,"navigation-tree-record":!0})}
				data-node-id=${e.id}
				type="button"
			>
				${e.label}
				<span>${e.kind}</span>
			</button>
			${this.renderChildren(e,t)}
		</li>
		`}render(){const e=this.service?.navigationTree.get();return e===void 0?n``:n`
		<nav aria-label=${e.navigationLabel}>
			${D(e.nodes.length>0,()=>n`
				<ul>
					${E(e.nodes,t=>this.renderNode(t,e))}
				</ul>
				`,()=>n`<p>No records are available in this project yet.</p>`)}
		</nav>
		`}};Be.styles=h`
	:host {
		display: block;
	}

	nav {
		font-size: var(--font-size-control);
	}

	ul {
		display: grid;
		gap: var(--size-2);
		list-style: none;
		margin: var(--size-0);
		padding: var(--size-0);
	}

	nav > ul {
		gap: var(--size-4);
	}

	.navigation-tree-item {
		align-items: center;
		display: grid;
		gap: var(--size-2);
		grid-template-columns: var(--size-11) minmax(var(--size-0), 1fr);
	}

	.navigation-tree-item > ul {
		border-left: var(--border-width) solid var(--color-border-sidebar-strong);
		grid-column: 2;
		margin: var(--size-2) var(--size-0) var(--size-0) var(--size-7);
		padding-left: var(--size-5);
	}

	button,
	.navigation-tree-spacer {
		font: inherit;
	}

	button[aria-expanded],
	.navigation-tree-spacer {
		align-items: center;
		display: inline-flex;
		height: var(--size-11);
		justify-content: center;
		width: var(--size-11);
	}

	button[aria-expanded] {
		background: transparent;
		border: var(--size-0);
		border-radius: var(--radius-control);
		color: var(--color-text-tertiary);
		cursor: pointer;
		padding: var(--size-0);
	}

	.navigation-tree-record {
		background: transparent;
		border: var(--size-0);
		border-radius: var(--radius-control);
		color: var(--color-text-inverse-muted);
		cursor: pointer;
		display: grid;
		font-weight: var(--font-weight-strong);
		gap: var(--size-1);
		padding: var(--size-4);
		text-align: left;
		width: 100%;
	}

	.navigation-tree-record span {
		color: var(--color-text-tertiary);
		font-size: var(--font-size-label);
		font-weight: var(--font-weight-heavy);
		letter-spacing: var(--letter-spacing-label);
		text-transform: uppercase;
	}

	button:hover,
	button:focus-visible {
		background: var(--color-surface-sidebar-hover);
		color: var(--color-surface-panel);
		outline: var(--size-1) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}

	.is-current {
		background: var(--color-surface-sidebar-selected);
		color: var(--color-surface-panel);
	}

	p {
		border: var(--border-width) dashed var(--color-border-sidebar-strong);
		color: var(--color-text-inverse-muted);
		font-size: var(--font-size-body);
		line-height: var(--line-height-body);
		margin: var(--size-0);
		padding: var(--size-12) var(--size-6);
		text-align: center;
	}
	`;aa([z({context:ia,subscribe:!0}),y()],Be.prototype,"service",2);Be=aa([b("kanban-navigation-tree")],Be);var $o=Object.defineProperty,ko=Object.getOwnPropertyDescriptor,oa=(e,t,a,i)=>{for(var r=i>1?void 0:i?ko(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&$o(t,a,r),r};const sa=Symbol("kanban-priority-badge-render-service");let Ue=class extends $(v){render(){const e=this.service?.priorityBadge.get();return e===void 0?n``:n`
		<span
			class=${O({"is-high":e.variant==="high","is-low":e.variant==="low","is-medium":e.variant==="medium","priority-badge":!0})}
			role="status"
		>
			${e.label}
		</span>
		`}};Ue.styles=h`
	:host {
		display: inline-flex;
	}
	.priority-badge {
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		color: var(--color-text-secondary);
		display: inline-flex;
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
		justify-content: center;
		line-height: var(--line-height-ui);
		padding: var(--size-2) var(--size-3);
		white-space: nowrap;
	}
	.priority-badge.is-high {
		background: var(--color-status-blocked-surface);
		border-color: var(--color-status-blocked-border);
		color: var(--color-status-blocked-text);
	}
	.priority-badge.is-medium {
		background: var(--color-comment-surface);
		border-color: var(--color-accent-secondary);
		color: var(--color-status-success-text);
	}
	.priority-badge.is-low {
		color: var(--color-text-tertiary);
	}
	`;oa([z({context:sa,subscribe:!0}),y()],Ue.prototype,"service",2);Ue=oa([b("kanban-priority-badge")],Ue);var zo=Object.defineProperty,Co=Object.getOwnPropertyDescriptor,Rt=(e,t,a,i)=>{for(var r=i>1?void 0:i?Co(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&zo(t,a,r),r};const na=Symbol("kanban-popover-menu-render-service");let So=0,de=class extends $(v){constructor(){super(),this.menuOpen=!1,this.menuId=`popover-menu-${++So}`}closeMenu(){const e=this.getMenu();e===null||!this.menuOpen||e.hidePopover()}getMenu(){return this.shadowRoot?.querySelector("[role=menu]")??null}getTrigger(){return this.shadowRoot?.querySelector(".popover-menu > button")??null}handleActionClick(e){const t=e.currentTarget.dataset.actionId,a=this.service;a===void 0||t===void 0||(a.performAction(t),this.dispatchEvent(new CustomEvent("kanban-popover-action",{bubbles:!0,composed:!0,detail:{actionId:t}})),this.closeMenu(),this.getTrigger()?.focus())}handleMenuKeydown(e){e.key==="Escape"&&(e.preventDefault(),this.closeMenu(),this.getTrigger()?.focus())}handleMenuToggle(e){this.menuOpen=e.newState==="open"}handleTriggerClick(){if(this.menuOpen){this.closeMenu();return}this.openMenu()}openMenu(){const e=this.getMenu();e===null||this.menuOpen||e.showPopover()}render(){const e=this.service?.menu.get();return e===void 0?n``:n`
		<div class="popover-menu">
			<button
				aria-controls=${this.menuId}
				aria-expanded=${String(this.menuOpen)}
				aria-haspopup="menu"
				@click=${this.handleTriggerClick}
				type="button"
			>
				${e.label}
				<span aria-hidden="true">...</span>
			</button>
			<div
				aria-label=${e.label}
				id=${this.menuId}
				popover="auto"
				role="menu"
				@keydown=${this.handleMenuKeydown}
				@toggle=${this.handleMenuToggle}
			>
				${E(e.actions,t=>n`
				<button
					data-action-id=${t.id}
					data-tone=${t.tone??""}
					@click=${this.handleActionClick}
					role="menuitem"
					type="button"
				>
					${t.label}
				</button>
				`)}
			</div>
		</div>
		`}};de.styles=h`
	:host {
		display: inline-block;
	}
	.popover-menu {
		display: inline-block;
		position: relative;
	}
	button {
		font: inherit;
	}
	.popover-menu > button {
		align-items: center;
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		color: var(--color-text-primary);
		cursor: pointer;
		display: inline-flex;
		font-size: var(--font-size-control);
		font-weight: var(--font-weight-heavy);
		gap: var(--size-4);
		line-height: var(--line-height-ui);
		min-height: var(--size-19);
		padding: var(--size-5) var(--size-6);
	}
	.popover-menu > button:hover,
	.popover-menu > button[aria-expanded=true] {
		background: var(--color-surface-subtle);
		border-color: var(--color-text-primary);
	}
	button:focus-visible {
		outline: var(--size-2) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}
	[role=menu] {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-panel);
		box-shadow: var(--shadow-card-hover);
		display: grid;
		min-width: var(--size-80);
		padding: var(--size-3);
		position: fixed;
	}
	[role=menu] button {
		background: transparent;
		border: var(--size-0);
		border-radius: var(--radius-control);
		color: var(--color-text-primary);
		cursor: pointer;
		font-size: var(--font-size-control);
		font-weight: var(--font-weight-strong);
		padding: var(--size-5) var(--size-6);
		text-align: left;
		white-space: nowrap;
	}
	[role=menu] button:hover {
		background: var(--color-surface-subtle);
	}
	[role=menu] button[data-tone=danger] {
		color: var(--color-status-blocked-text);
	}
	`;Rt([z({context:na,subscribe:!0}),y()],de.prototype,"service",2);Rt([y()],de.prototype,"menuOpen",2);de=Rt([b("kanban-popover-menu")],de);var _o=Object.defineProperty,Oo=Object.getOwnPropertyDescriptor,la=(e,t,a,i)=>{for(var r=i>1?void 0:i?Oo(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&_o(t,a,r),r};const ca=Symbol("kanban-record-summary-render-service");let qe=class extends $(v){render(){const e=this.service?.recordSummary.get();return e===void 0?n``:n`
		<article aria-label=${`Summary for ${e.reference}`}>
			<div class="primary">
				<span>${e.reference}</span>
				<h2>${e.title}</h2>
			</div>
			<dl>
				<div>
					<dt>Metadata</dt>
					<dd>${e.metadata}</dd>
				</div>
				<div>
					<dt>Owner</dt>
					<dd>${e.owner}</dd>
				</div>
			</dl>
		</article>
		`}};qe.styles=h`
	:host {
		display: block;
		min-width: var(--size-0);
	}
	article {
		display: grid;
		gap: var(--size-6);
		min-width: var(--size-0);
	}
	.primary {
		display: grid;
		gap: var(--size-2);
		min-width: var(--size-0);
	}
	.primary span,
	dt {
		color: var(--color-text-secondary);
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-heavy);
		letter-spacing: var(--letter-spacing-label);
		text-transform: uppercase;
	}
	h2 {
		color: var(--color-text-primary);
		font-family: var(--font-family-display);
		font-size: var(--font-size-title);
		font-weight: var(--font-weight-display);
		line-height: var(--line-height-tight);
		margin: var(--size-0);
		overflow: hidden;
		text-overflow: ellipsis;
	}
	dl {
		display: flex;
		flex-wrap: wrap;
		gap: var(--size-6) var(--size-10);
		margin: var(--size-0);
	}
	dl div {
		display: grid;
		gap: var(--size-2);
	}
	dd {
		color: var(--color-text-primary);
		font-size: var(--font-size-ui);
		font-weight: var(--font-weight-strong);
		margin: var(--size-0);
	}
	@media (max-width: 31.25rem) {
		h2 {
			font-size: var(--font-size-card-title);
		}
		dl {
			display: grid;
			gap: var(--size-4);
		}
	}
	`;la([z({context:ca,subscribe:!0}),y()],qe.prototype,"service",2);qe=la([b("kanban-record-summary")],qe);var Eo=Object.defineProperty,Po=Object.getOwnPropertyDescriptor,da=(e,t,a,i)=>{for(var r=i>1?void 0:i?Po(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Eo(t,a,r),r};const ua=Symbol("kanban-record-toolbar-render-service");let He=class extends $(v){getViewLabel(e){return`${e.slice(0,1).toUpperCase()}${e.slice(1)}`}handleAction(e){const t=e.currentTarget.dataset.actionId;t!==void 0&&(this.service?.performAction(t),this.dispatchEvent(new CustomEvent("kanban-record-toolbar-action",{bubbles:!0,composed:!0,detail:{actionId:t}})))}handleFilterChange(e){const t=e.target.value;this.service?.setFilter(t),this.dispatchEvent(new CustomEvent("kanban-record-toolbar-filter",{bubbles:!0,composed:!0,detail:{filter:t}}))}handleQueryInput(e){const t=e.target.value;this.service?.setQuery(t),this.dispatchEvent(new CustomEvent("kanban-record-toolbar-query",{bubbles:!0,composed:!0,detail:{query:t}}))}handleSearchSubmit(e){e.preventDefault()}handleViewChange(e){const t=e.currentTarget.dataset.view;t!=="board"&&t!=="table"||(this.service?.setView(t),this.dispatchEvent(new CustomEvent("kanban-record-toolbar-view",{bubbles:!0,composed:!0,detail:{view:t}})))}render(){const e=this.service?.recordToolbar.get();return e===void 0?n``:n`
		<section aria-label=${`${e.title} controls`}>
			<header>
				<div class="title">
					<code>${e.reference}</code>
					<h2>${e.title}</h2>
				</div>
				<div class="actions">
					${E(e.actions,t=>n`
					<button
						data-action-id=${t.id}
						@click=${this.handleAction}
						type="button"
					>
						${t.label}
					</button>
					`)}
				</div>
			</header>
			<div class="controls">
				<form
					@submit=${this.handleSearchSubmit}
					role="search"
				>
					<label>
						<span class="screen-reader-only">Search records</span>
						<input
							@input=${this.handleQueryInput}
							placeholder="Search records"
							type="search"
							.value=${e.query}
						>
					</label>
				</form>
				<label class="filter">
					<span>Filter</span>
					<select
						@change=${this.handleFilterChange}
						.value=${e.filter}
					>
						${E(e.filterOptions,t=>n`
						<option value=${t.value}>${t.label}</option>
						`)}
					</select>
				</label>
				<div
					aria-label="Record view"
					class="views"
					role="group"
				>
					${E(["board","table"],t=>n`
					<button
						aria-pressed=${String(e.view===t)}
						class=${O({"is-selected":e.view===t})}
						data-view=${t}
						@click=${this.handleViewChange}
						type="button"
					>
						${this.getViewLabel(t)}
					</button>
					`)}
				</div>
			</div>
		</section>
		`}};He.styles=h`
	:host {
		display: block;
	}
	section {
		background: var(--color-surface-canvas);
		border-bottom: var(--border-width) solid var(--color-border-subtle);
		display: grid;
		gap: var(--size-7);
		padding: var(--size-9) var(--size-16);
	}
	header,
	.actions,
	.controls,
	.views {
		align-items: center;
		display: flex;
	}
	header {
		gap: var(--size-8);
		justify-content: space-between;
	}
	.title {
		min-width: var(--size-0);
	}
	code {
		color: var(--color-text-secondary);
		font-size: var(--font-size-label);
		font-weight: var(--font-weight-heavy);
	}
	h2 {
		font-family: var(--font-family-display);
		font-size: var(--font-size-title);
		font-weight: var(--font-weight-display);
		line-height: var(--line-height-tight);
		margin: var(--size-2) var(--size-0) var(--size-0);
		overflow-wrap: anywhere;
	}
	.actions {
		flex: 0 0 auto;
		gap: var(--size-4);
	}
	.controls {
		gap: var(--size-5);
	}
	form {
		flex: 1 1 var(--size-104);
		min-width: var(--size-0);
	}
	input,
	select {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		color: var(--color-text-primary);
		font: inherit;
		font-size: var(--font-size-ui);
		min-height: var(--size-18);
		padding: var(--size-3) var(--size-4);
		width: 100%;
	}
	.filter {
		color: var(--color-text-secondary);
		display: grid;
		flex: 0 1 var(--size-80);
		font-size: var(--font-size-label);
		font-weight: var(--font-weight-heavy);
		gap: var(--size-2);
		letter-spacing: var(--letter-spacing-label);
		text-transform: uppercase;
	}
	.views {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		flex: 0 0 auto;
		overflow: hidden;
	}
	button {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		color: var(--color-text-primary);
		cursor: pointer;
		font: inherit;
		font-size: var(--font-size-ui);
		font-weight: var(--font-weight-strong);
		min-height: var(--size-18);
		padding: var(--size-3) var(--size-5);
	}
	.views button {
		background: transparent;
		border: var(--size-0);
		border-left: var(--border-width) solid var(--color-border-subtle);
	}
	.views button:first-child {
		border-left: var(--size-0);
	}
	.views button.is-selected {
		background: var(--color-surface-subtle);
	}
	button:hover {
		background: var(--color-surface-subtle);
	}
	input:focus-visible,
	select:focus-visible,
	button:focus-visible {
		outline: var(--border-width) solid var(--color-status-success);
		outline-offset: var(--size-1);
	}
	.screen-reader-only {
		clip: rect(var(--size-0), var(--size-0), var(--size-0), var(--size-0));
		height: var(--size-1);
		overflow: hidden;
		position: absolute;
		white-space: nowrap;
		width: var(--size-1);
	}
	@media (max-width: 47.5rem) {
		section {
			padding: var(--size-9);
		}
		header {
			align-items: flex-start;
		}
		.controls {
			display: grid;
			grid-template-columns: minmax(var(--size-0), 1fr) minmax(var(--size-0), 1fr);
		}
		form {
			grid-column: 1 / -1;
		}
		.filter {
			max-width: none;
		}
		.views {
			justify-self: end;
		}
	}
	`;da([z({context:ua,subscribe:!0}),y()],He.prototype,"service",2);He=da([b("kanban-record-toolbar")],He);var Ao=Object.defineProperty,Io=Object.getOwnPropertyDescriptor,va=(e,t,a,i)=>{for(var r=i>1?void 0:i?Io(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Ao(t,a,r),r};const ha=Symbol("kanban-relationship-list-render-service");let Ve=class extends $(v){renderRelationship(e){return n`
		<li>
			<article>
				<div class="relationship-summary">
					<span>${e.kind}</span>
					<strong>${e.title}</strong>
				</div>
				<small>${e.relation}</small>
			</article>
		</li>
		`}render(){const e=this.service?.relationshipList.get();return e===void 0?n``:n`
		<section>
			${D(e.relationships.length>0,()=>n`
				<ol
					aria-label=${e.label}
					aria-live="polite"
				>
					${it(e.relationships,t=>t.id,t=>this.renderRelationship(t))}
				</ol>
				`,()=>n`<p class="relationship-list-empty">No related records yet.</p>`)}
		</section>
		`}};Ve.styles=h`
	:host {
		display: block;
	}
	section {
		display: grid;
		gap: var(--size-5);
	}
	ol {
		display: grid;
		gap: var(--size-5);
		list-style: none;
		margin: var(--size-0);
		padding: var(--size-0);
	}
	article {
		align-items: center;
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		display: flex;
		gap: var(--size-6);
		justify-content: space-between;
		padding: var(--size-6);
	}
	.relationship-summary {
		display: grid;
		gap: var(--size-2);
		min-width: var(--size-0);
	}
	.relationship-summary span,
	small {
		color: var(--color-text-secondary);
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
	}
	strong {
		color: var(--color-text-primary);
		font-size: var(--font-size-ui);
		font-weight: var(--font-weight-strong);
		overflow: hidden;
		text-overflow: ellipsis;
		white-space: nowrap;
	}
	small {
		flex: 0 0 auto;
	}
	.relationship-list-empty {
		border: var(--border-width) dashed var(--color-border-subtle);
		color: var(--color-text-secondary);
		font-size: var(--font-size-body);
		line-height: var(--line-height-body);
		margin: var(--size-0);
		padding: var(--size-12) var(--size-6);
		text-align: center;
	}
	@media (max-width: 31.25rem) {
		article {
			align-items: flex-start;
			flex-direction: column;
		}
	}
	`;va([z({context:ha,subscribe:!0}),y()],Ve.prototype,"service",2);Ve=va([b("kanban-relationship-list")],Ve);var To=Object.defineProperty,Lo=Object.getOwnPropertyDescriptor,jt=(e,t,a,i)=>{for(var r=i>1?void 0:i?Lo(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&To(t,a,r),r};const ba=Symbol("kanban-select-menu-render-service");let or=0,ue=class extends $(v){constructor(){super(),this.listboxOpen=!1,this.triggerId=`select-menu-trigger-${++or}`,this.listboxId=`select-menu-listbox-${or}`}closeListbox(){const e=this.getListbox();e===null||!this.listboxOpen||e.hidePopover()}getListbox(){return this.shadowRoot?.querySelector("[role=listbox]")??null}getOptionElements(){return[...this.shadowRoot?.querySelectorAll("[role=option]")??[]]}getTrigger(){return this.shadowRoot?.querySelector("button.select-menu-trigger")??null}handleListboxToggle(e){this.listboxOpen=e.newState==="open"}handleOptionClick(e){const t=e.currentTarget;this.selectOption(t.dataset.value)}handleOptionKeydown(e){const t=e.currentTarget,a=this.getOptionElements(),i=a.indexOf(t);if(e.key==="ArrowDown"){e.preventDefault(),a[(i+1)%a.length]?.focus();return}if(e.key==="ArrowUp"){e.preventDefault(),a[(i-1+a.length)%a.length]?.focus();return}if(e.key==="Home"){e.preventDefault(),a[0]?.focus();return}if(e.key==="End"){e.preventDefault(),a.at(-1)?.focus();return}if(e.key==="Enter"||e.key===" "){e.preventDefault(),this.selectOption(t.dataset.value);return}e.key==="Escape"&&(e.preventDefault(),this.closeListbox(),this.getTrigger()?.focus())}handleTriggerClick(){if(this.listboxOpen){this.closeListbox();return}this.openListbox()}handleTriggerKeydown(e){if(e.key!=="ArrowDown"&&e.key!=="ArrowUp")return;e.preventDefault(),this.openListbox();const t=this.getOptionElements();if(e.key==="ArrowDown"){t[0]?.focus();return}t.at(-1)?.focus()}openListbox(){const e=this.getListbox();e===null||this.listboxOpen||e.showPopover()}selectOption(e){const t=this.service,a=t?.selectMenu.get();t===void 0||a===void 0||a.disabled||e===void 0||(t.select(e),this.dispatchEvent(new CustomEvent("kanban-select-menu-change",{bubbles:!0,composed:!0,detail:{name:a.name,value:e}})),this.closeListbox(),this.getTrigger()?.focus())}render(){const e=this.service?.selectMenu.get();return e===void 0?n``:n`
		<div class="select-menu">
			<label for=${this.triggerId}>${e.label}</label>
			<button
				aria-controls=${this.listboxId}
				aria-expanded=${String(this.listboxOpen)}
				aria-haspopup="listbox"
				class="select-menu-trigger"
				?disabled=${e.disabled}
				id=${this.triggerId}
				@keydown=${this.handleTriggerKeydown}
				@click=${this.handleTriggerClick}
				type="button"
			>
				${e.options.find(t=>t.value===e.value)?.label}
			</button>
			<div
				aria-label=${e.label}
				id=${this.listboxId}
				popover="auto"
				role="listbox"
				@toggle=${this.handleListboxToggle}
			>
				${E(e.options,t=>n`
				<div
					aria-selected=${String(t.value===e.value)}
					data-value=${t.value}
					role="option"
					tabindex=${t.value===e.value?"0":"-1"}
					@click=${this.handleOptionClick}
					@keydown=${this.handleOptionKeydown}
				>
					${t.label}
				</div>
				`)}
			</div>
		</div>
		`}};ue.styles=h`
	:host {
		display: block;
	}
	.select-menu {
		display: grid;
		gap: var(--size-4);
	}
	.select-menu label {
		color: var(--color-text-secondary);
		font-size: var(--font-size-label);
		font-weight: var(--font-weight-heavy);
		letter-spacing: var(--letter-spacing-label);
		text-transform: uppercase;
	}
	.select-menu-trigger {
		anchor-name: --select-menu-trigger;
		align-items: center;
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		color: var(--color-text-primary);
		cursor: pointer;
		display: flex;
		font: inherit;
		font-size: var(--font-size-control);
		font-weight: var(--font-weight-strong);
		justify-content: space-between;
		line-height: var(--line-height-ui);
		min-height: var(--size-19);
		padding: var(--size-5) var(--size-7);
		text-align: left;
		width: 100%;
	}
	.select-menu-trigger::after {
		border: var(--size-2) solid transparent;
		border-top-color: currentColor;
		content: "";
		margin-left: var(--size-4);
		margin-top: var(--size-1);
	}
	.select-menu-trigger:hover {
		border-color: var(--color-text-primary);
	}
	.select-menu-trigger:focus-visible,
	[role=option]:focus-visible {
		outline: var(--size-2) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}
	.select-menu-trigger:disabled {
		background: var(--color-surface-subtle);
		border-color: var(--color-border-subtle);
		color: var(--color-text-tertiary);
		cursor: not-allowed;
	}
	[role=listbox] {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		box-shadow: 0 var(--size-6) var(--size-14) var(--color-overlay-preview-scrim);
		margin: var(--size-4) var(--size-0) var(--size-0);
		min-width: anchor-size(width);
		overflow: hidden;
		padding: var(--size-2);
		position: fixed;
		position-anchor: --select-menu-trigger;
		left: anchor(left);
		top: anchor(bottom);
	}
	[role=option] {
		cursor: pointer;
		padding: var(--size-5) var(--size-7);
	}
	[role=option]:hover,
	[role=option][aria-selected=true] {
		background: var(--color-surface-subtle);
	}
	`;jt([z({context:ba,subscribe:!0}),y()],ue.prototype,"service",2);jt([y()],ue.prototype,"listboxOpen",2);ue=jt([b("kanban-select-menu")],ue);var Do=Object.defineProperty,Ro=Object.getOwnPropertyDescriptor,pa=(e,t,a,i)=>{for(var r=i>1?void 0:i?Ro(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Do(t,a,r),r};const fa=Symbol("kanban-sidebar-render-service");let We=class extends $(v){handleCollapse(){const e=this.service?.sidebar.get();if(e===void 0)return;const t=!e.collapsed;this.service?.setCollapsed(t),this.dispatchEvent(new CustomEvent("kanban-sidebar-collapse",{bubbles:!0,composed:!0,detail:{collapsed:t}}))}render(){const e=this.service?.sidebar.get();return e===void 0?n``:n`
		<aside
			aria-label=${e.navigationLabel}
			class=${O({"is-collapsed":e.collapsed,"sidebar-shell":!0})}
		>
			<div class="brand">
				<span aria-hidden="true" class="brand-mark">A</span>
				<span class="brand-label">${e.brandLabel}</span>
				<button
					@click=${this.handleCollapse}
					aria-label=${e.collapsed?"Expand sidebar":"Collapse sidebar"}
					type="button"
				>
					<span aria-hidden="true">${e.collapsed?">":"<"}</span>
				</button>
			</div>
			<div ?hidden=${e.collapsed} class="navigation-content">
				<slot></slot>
			</div>
		</aside>
		`}};We.styles=h`
	:host {
		display: block;
		min-height: 100%;
	}

	.sidebar-shell {
		background: var(--color-surface-sidebar);
		box-sizing: border-box;
		color: var(--color-text-inverse);
		min-height: 100%;
		padding: var(--size-14) var(--size-10);
	}

	.brand {
		align-items: center;
		display: flex;
		font-size: var(--font-size-brand);
		font-weight: var(--font-weight-heavy);
		gap: var(--size-5);
	}

	.brand-mark {
		align-items: center;
		background: var(--color-accent);
		border-radius: var(--radius-control);
		color: var(--color-surface-sidebar);
		display: inline-flex;
		height: var(--size-13);
		justify-content: center;
		width: var(--size-13);
	}

	button {
		align-items: center;
		background: transparent;
		border: var(--border-width) solid var(--color-border-sidebar-control);
		border-radius: var(--radius-control);
		color: var(--color-text-inverse);
		cursor: pointer;
		display: inline-flex;
		font: inherit;
		height: var(--size-15);
		justify-content: center;
		margin-left: auto;
		padding: var(--size-0);
		width: var(--size-15);
	}

	button:focus-visible {
		outline: var(--size-2) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}

	.navigation-content {
		margin-top: var(--size-14);
	}

	.is-collapsed {
		padding: var(--size-14) var(--size-6);
	}

	.is-collapsed .brand {
		justify-content: center;
	}

	.is-collapsed .brand-label,
	.is-collapsed .brand-mark {
		display: none;
	}

	.is-collapsed button {
		border-color: var(--color-text-tertiary);
		color: var(--color-accent);
		margin-left: var(--size-0);
	}
	`;pa([z({context:fa,subscribe:!0}),y()],We.prototype,"service",2);We=pa([b("kanban-sidebar")],We);var jo=Object.defineProperty,No=Object.getOwnPropertyDescriptor,ma=(e,t,a,i)=>{for(var r=i>1?void 0:i?No(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&jo(t,a,r),r};const ga=Symbol("kanban-shortcut-hint-render-service");let Ze=class extends $(v){render(){const e=this.service?.shortcutHint.get();return e===void 0?n``:n`
		<span
			aria-label=${`Keyboard shortcut: ${e.keys.join(" plus ")}`}
			role="group"
		>
			${E(e.keys,(t,a)=>n`
				${D(a>0,()=>n`<span aria-hidden="true" class="shortcut-separator">+</span>`)}
				<kbd>${t}</kbd>
			`)}
		</span>
		`}};Ze.styles=h`
	:host,
	span {
		align-items: center;
		display: inline-flex;
	}
	span {
		color: var(--color-text-secondary);
		font-family: var(--font-family-mono);
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
		gap: var(--size-1);
		line-height: var(--line-height-ui);
		white-space: nowrap;
	}
	kbd {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-bottom-width: var(--size-1);
		border-radius: var(--radius-control);
		box-shadow: var(--shadow-card);
		color: var(--color-text-primary);
		font: inherit;
		min-width: var(--size-10);
		padding: var(--size-2) var(--size-3);
		text-align: center;
	}
	.shortcut-separator {
		color: var(--color-text-tertiary);
	}
	`;ma([z({context:ga,subscribe:!0}),y()],Ze.prototype,"service",2);Ze=ma([b("kanban-shortcut-hint")],Ze);var Fo=Object.defineProperty,Ko=Object.getOwnPropertyDescriptor,ya=(e,t,a,i)=>{for(var r=i>1?void 0:i?Ko(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Fo(t,a,r),r};const wa=Symbol("kanban-skeleton-render-service");let Ge=class extends $(v){getBusyLabel(e){return e==="panel"?"Loading record panel":`Loading ${e}`}renderCardLayout(){return n`
		<div
			aria-hidden="true"
			class="skeleton-card"
		>
			<span class="skeleton-block skeleton-title"></span>
			<span class="skeleton-block skeleton-line"></span>
			<span class="skeleton-block skeleton-line is-short"></span>
			<div class="skeleton-card-meta">
				<span class="skeleton-block skeleton-chip"></span>
				<span class="skeleton-block skeleton-meta"></span>
			</div>
		</div>
		`}renderPanelLayout(){return n`
		<div
			aria-hidden="true"
			class="skeleton-panel"
		>
			<div class="skeleton-panel-header">
				<span class="skeleton-block skeleton-kicker"></span>
				<span class="skeleton-block skeleton-panel-title"></span>
			</div>
			<span class="skeleton-block skeleton-line"></span>
			<span class="skeleton-block skeleton-line"></span>
			<span class="skeleton-block skeleton-line is-short"></span>
			<div class="skeleton-panel-section">
				<span class="skeleton-block skeleton-kicker"></span>
				<span class="skeleton-block skeleton-line"></span>
				<span class="skeleton-block skeleton-line is-short"></span>
			</div>
		</div>
		`}renderTableLayout(){return n`
		<div
			aria-hidden="true"
			class="skeleton-table"
		>
			<div class="skeleton-table-head">
				<span class="skeleton-block skeleton-heading"></span>
				<span class="skeleton-block skeleton-heading"></span>
				<span class="skeleton-block skeleton-heading"></span>
			</div>
			<div class="skeleton-table-row">
				<span class="skeleton-block skeleton-cell"></span>
				<span class="skeleton-block skeleton-cell"></span>
				<span class="skeleton-block skeleton-cell is-short"></span>
			</div>
			<div class="skeleton-table-row">
				<span class="skeleton-block skeleton-cell"></span>
				<span class="skeleton-block skeleton-cell"></span>
				<span class="skeleton-block skeleton-cell is-short"></span>
			</div>
			<div class="skeleton-table-row">
				<span class="skeleton-block skeleton-cell"></span>
				<span class="skeleton-block skeleton-cell"></span>
				<span class="skeleton-block skeleton-cell is-short"></span>
			</div>
		</div>
		`}render(){const e=this.service?.skeleton.get();return e===void 0?n``:n`
		<div
			aria-busy="true"
			aria-label=${this.getBusyLabel(e.layout)}
			role="status"
		>
			${be(e.layout,[["card",()=>this.renderCardLayout()],["panel",()=>this.renderPanelLayout()],["table",()=>this.renderTableLayout()]])}
		</div>
		`}};Ge.styles=h`
	:host {
		display: block;
	}
	.skeleton-block {
		background: var(--color-surface-subtle);
		border-radius: var(--radius-control);
		display: block;
	}
	.skeleton-card,
	.skeleton-panel {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-panel);
		display: grid;
		gap: var(--size-5);
		padding: var(--size-8);
	}
	.skeleton-title {
		height: var(--size-8);
		width: 68%;
	}
	.skeleton-line {
		height: var(--size-4);
		width: 100%;
	}
	.skeleton-line.is-short {
		width: 58%;
	}
	.skeleton-card-meta {
		align-items: center;
		display: flex;
		justify-content: space-between;
		margin-top: var(--size-3);
	}
	.skeleton-chip {
		height: var(--size-8);
		width: var(--size-30);
	}
	.skeleton-meta {
		height: var(--size-4);
		width: var(--size-24);
	}
	.skeleton-table {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-panel);
		overflow: hidden;
	}
	.skeleton-table-head,
	.skeleton-table-row {
		align-items: center;
		border-bottom: var(--border-width) solid var(--color-border-subtle);
		display: grid;
		gap: var(--size-7);
		grid-template-columns: minmax(var(--size-30), .7fr) minmax(var(--size-50), 2fr) minmax(var(--size-30), .6fr);
		padding: var(--size-7) var(--size-8);
	}
	.skeleton-table-row:last-child {
		border-bottom: var(--size-0);
	}
	.skeleton-heading {
		height: var(--size-3);
		width: 64%;
	}
	.skeleton-cell {
		height: var(--size-4);
		width: 86%;
	}
	.skeleton-cell.is-short {
		width: 100%;
	}
	.skeleton-panel-header {
		display: grid;
		gap: var(--size-4);
		margin-bottom: var(--size-3);
	}
	.skeleton-kicker {
		height: var(--size-3);
		width: var(--size-24);
	}
	.skeleton-panel-title {
		height: var(--size-9);
		width: 72%;
	}
	.skeleton-panel-section {
		border-top: var(--border-width) solid var(--color-border-subtle);
		display: grid;
		gap: var(--size-4);
		margin-top: var(--size-6);
		padding-top: var(--size-7);
	}
	@media (max-width: 40rem) {
		.skeleton-table-head,
		.skeleton-table-row {
			gap: var(--size-4);
			grid-template-columns: minmax(var(--size-24), .7fr) minmax(var(--size-40), 1.6fr) minmax(var(--size-24), .6fr);
			padding: var(--size-6);
		}
	}
	`;ya([z({context:wa,subscribe:!0}),y()],Ge.prototype,"service",2);Ge=ya([b("kanban-skeleton")],Ge);var Mo=Object.defineProperty,Bo=Object.getOwnPropertyDescriptor,xa=(e,t,a,i)=>{for(var r=i>1?void 0:i?Bo(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Mo(t,a,r),r};const $a=Symbol("kanban-status-badge-render-service");let Ye=class extends $(v){render(){const e=this.service?.statusBadge.get();return e===void 0?n``:n`
		<span
			class=${O({"is-active":e.variant==="active","is-blocked":e.variant==="blocked","is-default":e.variant==="default","is-muted":e.variant==="muted","status-badge":!0})}
			role="status"
		>
			${e.label}
		</span>
		`}};Ye.styles=h`
	:host {
		display: inline-flex;
	}

	.status-badge {
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-control);
		color: var(--color-text-secondary);
		display: inline-flex;
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
		justify-content: center;
		line-height: var(--line-height-ui);
		padding: var(--size-2) var(--size-3);
		white-space: nowrap;
	}

	.status-badge.is-active {
		background: var(--color-comment-surface);
		border-color: var(--color-status-success);
		color: var(--color-status-success-text);
	}

	.status-badge.is-blocked {
		background: var(--color-status-blocked-surface);
		border-color: var(--color-status-blocked-border);
		color: var(--color-status-blocked-text);
	}

	.status-badge.is-default {
		background: var(--color-surface-subtle);
		border-color: var(--color-border-subtle);
	}

	.status-badge.is-muted {
		color: var(--color-text-tertiary);
	}
	`;xa([z({context:$a,subscribe:!0}),y()],Ye.prototype,"service",2);Ye=xa([b("kanban-status-badge")],Ye);var Uo=Object.defineProperty,qo=Object.getOwnPropertyDescriptor,ka=(e,t,a,i)=>{for(var r=i>1?void 0:i?qo(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Uo(t,a,r),r};const za=Symbol("kanban-tabs-render-service");let Qe=class extends $(v){handleSelect(e){const a=e.currentTarget.dataset.tabId;a!==void 0&&(this.service?.selectTab(a),this.dispatchEvent(new CustomEvent("kanban-tabs-select",{bubbles:!0,composed:!0,detail:{tabId:a}})))}getAriaCurrent(e,t){return e===t?"page":"false"}render(){const e=this.service?.tabs.get();return e===void 0?n``:n`
		<nav
			aria-label="Entity views"
			class="entity-tabs"
		>
			${E(e.tabs,t=>n`
			<button
				aria-current=${this.getAriaCurrent(t.id,e.activeTabId)}
				class=${O({"entity-tab":!0,"is-active":t.id===e.activeTabId})}
				data-tab-id=${t.id}
				@click=${this.handleSelect}
				type="button"
			>
				${t.label}
			</button>
			`)}
		</nav>
		`}};Qe.styles=h`
	:host {
		display: block;
	}

	.entity-tabs {
		border-bottom: var(--border-width) solid var(--color-border-subtle);
		display: flex;
		gap: var(--size-1);
		overflow-x: auto;
	}

	.entity-tab {
		background: transparent;
		border: var(--size-0);
		border-bottom: var(--size-1) solid transparent;
		color: var(--color-text-secondary);
		cursor: pointer;
		flex: 0 0 auto;
		font-family: var(--font-family-ui);
		font-size: var(--font-size-control);
		font-weight: var(--font-weight-heavy);
		padding: var(--size-5) var(--size-6);
	}

	.entity-tab.is-active {
		border-bottom-color: var(--color-text-primary);
		color: var(--color-text-primary);
	}

	.entity-tab:focus-visible {
		outline: var(--size-1) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}
	`;ka([z({context:za,subscribe:!0}),y()],Qe.prototype,"service",2);Qe=ka([b("kanban-tabs")],Qe);var Ho=Object.defineProperty,Vo=Object.getOwnPropertyDescriptor,Ca=(e,t,a,i)=>{for(var r=i>1?void 0:i?Vo(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Ho(t,a,r),r};const Sa=Symbol("kanban-unsaved-changes-render-service");let Je=class extends $(v){render(){const e=this.service?.unsavedChanges.get();return n`
		${D(e?.pending,()=>n`
			<span
				aria-live="polite"
				class="unsaved-changes-indicator"
				role="status"
			>
				<span
					aria-hidden="true"
					class="unsaved-changes-marker"
				></span>
				<span>Unsaved changes</span>
			</span>
			`,()=>n``)}
		`}};Je.styles=h`
	:host {
		display: inline-flex;
	}
	.unsaved-changes-indicator {
		align-items: center;
		background: var(--color-status-blocked-surface);
		border: var(--border-width) solid var(--color-status-blocked-border);
		border-radius: var(--radius-control);
		color: var(--color-status-blocked-text);
		display: inline-flex;
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-strong);
		gap: var(--size-3);
		line-height: var(--line-height-ui);
		padding: var(--size-2) var(--size-3);
		white-space: nowrap;
	}
	.unsaved-changes-marker {
		background: var(--color-accent-warning);
		border-radius: 50%;
		height: var(--size-3);
		width: var(--size-3);
	}
	`;Ca([z({context:Sa,subscribe:!0}),y()],Je.prototype,"service",2);Je=Ca([b("kanban-unsaved-changes")],Je);const Wo={detail:"Keep pending edits stable through snapshot refresh",summary:"R. Lee moved ISS-318 to In progress",time:"2026-08-26T10:24:00Z",timeLabel:"Today, 10:24",tone:"accent"};class Zo{constructor(){this.activityEvent=m(Wo)}}function Go(){return new Zo}const Yo={entries:[{detail:"Keep pending edits stable through snapshot refresh",id:"activity-1",summary:"R. Lee moved ISS-318 to In progress",time:"2026-08-26T10:24:00Z",timeLabel:"Today, 10:24",tone:"accent"},{detail:"Serve the board through a detached local runtime",id:"activity-2",summary:"ADR-014 was accepted",time:"2026-08-26T09:46:00Z",timeLabel:"Today, 09:46",tone:"default"},{detail:"Waiting on the local server lifecycle decision",id:"activity-3",summary:"ISS-319 was marked blocked",time:"2026-08-25T16:12:00Z",timeLabel:"Yesterday, 16:12",tone:"warning"}],label:"Initiative activity"};class Qo{constructor(){this.activityTimeline=m(Yo)}}function Jo(){return new Qo}const Xo={mainLabel:"Kanban workspace",sidebarCollapsed:!1};class es{constructor(){this.appShell=m(Xo)}openMobileNavigation(){}setSidebarCollapsed(t){this.appShell.set({...this.appShell.get(),sidebarCollapsed:t})}}function ts(){return new es}const rs={label:"Issue Kanban board"};class as{constructor(){this.board=m(rs),this.openedCardIds=[]}openCard(t){this.openedCardIds.push(t)}}function is(){return new as}const os={disabled:!1,label:"Create issue",loading:!1,variant:"primary"};class ss{constructor(){this.activationCount=0,this.button=m(os)}activate(){this.activationCount+=1}}function ns(){return new ss}const ls={items:["Workspace","Initiative","Portable Kanban design system"],label:"Record location"};class cs{constructor(){this.breadcrumbTrail=m(ls)}}function ds(){return new cs}const us={blockerCount:1,due:{label:"Today",overdue:!1},id:"issue-322",isBlocked:!0,owner:"R. Lee",priority:{label:"High",variant:"high"},reference:"ISS-322",relationshipCount:2,status:{label:"Todo",variant:"default"},title:"Define the board-server write contract"};class vs{constructor(){this.card=m(us),this.openedCardIds=[]}openCard(t){this.openedCardIds.push(t)}}function hs(){return new vs}const bs={blockerCount:2,due:{label:"Overdue",overdue:!0},owner:"R. Lee",priority:{label:"High",variant:"high"},reference:"ISS-322",relationshipCount:1,status:{label:"Todo",variant:"default"}};class ps{constructor(){this.cardMetadata=m(bs)}}function fs(){return new ps}const ms={cardCount:2,id:"todo",title:"Todo"};class gs{constructor(){this.column=m(ms)}}function ys(){return new gs}const ws={isPosting:!1,message:"",placeholder:"Write a comment",postLabel:"Post comment"};class xs{constructor(){this.commentComposer=m(ws),this.postedMessages=[]}postComment(t){this.postedMessages.push(t),this.setMessage("")}setMessage(t){this.commentComposer.set({...this.commentComposer.get(),message:t})}}function $s(){return new xs}const ks={author:"R. Lee",canEdit:!0,id:"comment-1",message:"Keep server behavior identical for local and cloud workspaces.",publishedAt:"2026-08-26T09:30:00Z",publishedLabel:"Today at 09:30"};class zs{constructor(){this.comment=m(ks),this.deletedCommentIds=[],this.editedComments=[]}deleteComment(t){this.deletedCommentIds.push(t)}editComment(t){this.editedComments.push(t)}}function Cs(){return new zs}const Ss={comments:[{author:"You",id:"comment-1",message:"Keep server behavior identical for local and cloud workspaces.",publishedAt:"2026-08-26T10:24:00Z",publishedLabel:"Today, 10:24"},{author:"R. Lee",id:"comment-2",message:"Document the storage contract before the migration.",publishedAt:"2026-08-26T10:28:00Z",publishedLabel:"Today, 10:28"}],label:"Issue comments"};class _s{constructor(){this.commentThread=m(Ss)}}function Os(){return new _s}const Es={caption:"Plans",columns:[{id:"reference",label:"Record"},{id:"summary",label:"Summary"},{id:"scope",label:"Scope"},{id:"status",label:"Status"}],rows:[{description:"Local server boundary, mutation handling, and browser recovery.",reference:"PLAN-014",scope:"4 issues",status:"In progress",title:"Kanban runtime delivery"},{description:"Column behavior, record overlays, and saved view state.",reference:"PLAN-015",scope:"3 issues",status:"Ready",title:"Board interaction polish"}]};class Ps{constructor(){this.entityTable=m(Es),this.openedEntityReferences=[]}openEntity(t){this.openedEntityReferences.push(t)}}function As(){return new Ps}const Is={actionLabel:"New plan",description:"Ordered work outlines for the initiative.",label:"Plans",title:"Delivery plans"};class Ts{constructor(){this.activationCount=0,this.entityView=m(Is)}activate(){this.activationCount+=1}}function Ls(){return new Ts}const Ds={label:"Title",multiline:!1,value:"Define the board-server write contract"};class Rs{constructor(){this.fieldDisplay=m(Ds)}}function js(){return new Rs}const Ns={disabled:!1,kind:"text",label:"Title",name:"title",placeholder:"Enter a title",required:!0,value:"Define the board-server write contract"};class Fs{constructor(){this.fieldEditor=m(Ns),this.fieldValues=[]}setFieldValue(t){this.fieldValues.push(t),this.fieldEditor.set({...this.fieldEditor.get(),value:t})}}function Ks(){return new Fs}const Ms={controls:[{disabled:!1,id:"save",kind:"button",label:"Save changes"},{disabled:!1,href:"#record-details",id:"details",kind:"link",label:"View details"},{disabled:!1,id:"status",kind:"select",label:"Status",options:["Todo","In progress","Done"],value:"Todo"},{disabled:!0,id:"archive",kind:"button",label:"Archive issue"}],description:"Use Tab and Shift+Tab to move through the enabled controls.",title:"Record actions",typeLabel:"Keyboard navigation"};class Bs{constructor(){this.keyboardFocus=m(Ms)}activate(t){this.activationControlId=t}change(t,a){this.changedValue=a;const i=this.keyboardFocus.get();this.keyboardFocus.set({...i,controls:i.controls.map(r=>r.id!==t||r.kind!=="select"?r:{...r,value:a})})}}function Us(){return new Bs}const qs={action:"create",disabled:!1,label:"Create",loading:!1};class Hs{constructor(){this.activationCount=0,this.iconButton=m(qs)}activate(){this.activationCount+=1}}function Vs(){return new Hs}const Ws={detail:"2 blockers",label:"Issue details",open:!1,reference:"ISS-322",title:"Define the board-server write contract"};class Zs{constructor(){this.issueOverlay=m(Ws)}open(){this.issueOverlay.set({...this.issueOverlay.get(),open:!0})}close(){this.issueOverlay.set({...this.issueOverlay.get(),open:!1})}}function Gs(){return new Zs}const Ys={expandedNodeIds:["project-agent-logbook","epic-platform-foundations","initiative-editable-kanban-board"],navigationLabel:"Project, epic, initiative, and record navigation",nodes:[{children:[{children:[{children:[{current:!0,id:"issue-navigation-tree",kind:"Issue",label:"Implement Navigation tree component"},{id:"issue-board-contract",kind:"Issue",label:"Define the board-server write contract"}],id:"initiative-editable-kanban-board",kind:"Initiative",label:"Editable Kanban board"}],id:"epic-platform-foundations",kind:"Epic",label:"Platform foundations"}],id:"project-agent-logbook",kind:"Project",label:"Agent Logbook"}]};class Qs{constructor(){this.navigationTree=m(Ys),this.selectedNodeIds=[],this.toggledNodeIds=[]}selectNode(t){this.selectedNodeIds.push(t)}toggleNode(t){this.toggledNodeIds.push(t);const a=this.navigationTree.get(),i=a.expandedNodeIds.includes(t)?a.expandedNodeIds.filter(r=>r!==t):[...a.expandedNodeIds,t];this.navigationTree.set({...a,expandedNodeIds:i})}}function Js(){return new Qs}const Xs={brandLabel:"agent-logbook",groups:[{items:[{current:!0,id:"initiative-editable-kanban-board",label:"Editable Kanban board",reference:"INIT-KANBAN"},{id:"initiative-local-daemon",label:"Local daemon",reference:"INIT-DAEMON"}],label:"Platform foundations"},{items:[{id:"initiative-planning-models",label:"Planning models",reference:"INIT-PLANS"},{id:"initiative-review-history",label:"Review history",reference:"INIT-HISTORY"}],label:"Workflow intelligence"}],navigationLabel:"Project and initiative navigation",open:!0,projectLabel:"Agent Logbook"};class en{constructor(){this.closeCount=0,this.mobileNavigationDrawer=m(Xs),this.openCount=0,this.selectedItemIds=[],this.projectSelectionCount=0}close(){this.closeCount+=1,this.mobileNavigationDrawer.set({...this.mobileNavigationDrawer.get(),open:!1})}open(){this.openCount+=1,this.mobileNavigationDrawer.set({...this.mobileNavigationDrawer.get(),open:!0})}selectItem(t){this.selectedItemIds.push(t)}selectProject(){this.projectSelectionCount+=1}}function tn(){return new en}const rn={label:"High",variant:"high"};class an{constructor(){this.priorityBadge=m(rn)}}function on(){return new an}const sn={actions:[{id:"edit",label:"Edit issue"},{id:"duplicate",label:"Duplicate issue"},{id:"archive",label:"Archive issue",tone:"danger"}],label:"Issue actions"};class nn{constructor(){this.menu=m(sn),this.performedActionIds=[]}performAction(t){this.performedActionIds.push(t)}}function ln(){return new nn}const cn={metadata:"Issue",owner:"R. Lee",reference:"ISS-322",title:"Define the board-server write contract"};class dn{constructor(){this.recordSummary=m(cn)}}function un(){return new dn}const vn={actions:[{id:"details",label:"Record details"},{id:"create",label:"Create issue"}],filter:"all",filterOptions:[{label:"All issues",value:"all"},{label:"Todo",value:"todo"},{label:"In progress",value:"in-progress"},{label:"Blocked",value:"blocked"}],query:"",reference:"INIT-05",title:"Editable Kanban board",view:"board"};class hn{constructor(){this.actionIds=[],this.filterValues=[],this.queryValues=[],this.recordToolbar=m(vn),this.viewValues=[]}performAction(t){this.actionIds.push(t)}setFilter(t){this.filterValues.push(t)}setQuery(t){this.queryValues.push(t)}setView(t){this.viewValues.push(t)}}function bn(){return new hn}const pn={label:"Issue relationships",relationships:[{id:"relationship-1",kind:"Initiative",relation:"Parent",title:"Editable Kanban board"},{id:"relationship-2",kind:"Issue",relation:"Blocks",title:"Start detached Kanban server"},{id:"relationship-3",kind:"PRD",relation:"Context",title:"Independent Kanban application"}]};class fn{constructor(){this.relationshipList=m(pn)}}function mn(){return new fn}const gn={disabled:!1,label:"Status",name:"status",options:[{label:"Todo",value:"Todo"},{label:"In progress",value:"In progress"},{label:"Blocked",value:"Blocked"},{label:"Done",value:"Done"}],value:"Todo"};class yn{constructor(){this.selectMenu=m(gn)}select(t){this.selectMenu.set({...this.selectMenu.get(),value:t})}}function wn(){return new yn}const xn={brandLabel:"agent-logbook",collapsed:!1,navigationLabel:"Project and initiative navigation"};class $n{constructor(){this.collapsedStates=[],this.sidebar=m(xn)}setCollapsed(t){this.collapsedStates.push(t),this.sidebar.set({...this.sidebar.get(),collapsed:t})}}function kn(){return new $n}const zn={keys:["Cmd","K"]};class Cn{constructor(){this.shortcutHint=m(zn)}}function Sn(){return new Cn}const _n={layout:"card"};class On{constructor(){this.skeleton=m(_n)}}function En(){return new On}const Pn={label:"In progress",variant:"active"};class An{constructor(){this.statusBadge=m(Pn)}}function In(){return new An}const Tn={activeTabId:"issues",tabs:[{id:"issues",label:"Issues"},{id:"plans",label:"Plans"},{id:"prds",label:"PRDs"},{id:"adrs",label:"ADRs"},{id:"debt",label:"Debt"},{id:"graph",label:"Graph"},{id:"activity",label:"Activity"}]};class Ln{constructor(){this.selectedTabIds=[],this.tabs=m(Tn)}selectTab(t){this.selectedTabIds.push(t),this.tabs.set({...this.tabs.get(),activeTabId:t})}}function Dn(){return new Ln}const Rn={pending:!0};class jn{constructor(){this.unsavedChanges=m(Rn)}}function Nn(){return new jn}const Fn={description:"A timestamped record change for use in an activity timeline.",id:"kanban-activity-event",label:"Kanban Activity event",render:()=>n`<kanban-activity-event></kanban-activity-event>`,sectionLabel:"Kanban Activity event fixture"},Kn={description:"A chronological activity sequence with normal and warning record changes.",id:"kanban-activity-timeline",label:"Kanban Activity timeline",render:()=>n`<kanban-activity-timeline></kanban-activity-timeline>`,sectionLabel:"Kanban Activity timeline fixture"},Mn={description:"A responsive composition shell for navigation, record controls, content, and mobile navigation.",id:"kanban-app-shell",label:"Kanban App shell",render:()=>n`
	<kanban-app-shell>
		<aside
			aria-label="Project and initiative navigation"
			slot="sidebar"
		>
			Navigation
		</aside>
		<header slot="header">Editable Kanban board</header>
		<nav
			aria-label="Entity views"
			slot="tabs"
		>
			Issues
		</nav>
		<section slot="content">Board content</section>
		<aside
			aria-label="Mobile navigation"
			slot="mobile-navigation-drawer"
		>
			Navigation
		</aside>
	</kanban-app-shell>
	`,sectionLabel:"Kanban App shell fixture"};var Bn=Object.defineProperty,Un=Object.getOwnPropertyDescriptor,Z=(e,t,a,i)=>{for(var r=i>1?void 0:i?Un(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&Bn(t,a,r),r};const H=[{cardCount:2,cards:[{blockerCount:2,due:{label:"Today",overdue:!1},id:"issue-322",isBlocked:!1,owner:"R. Lee",priority:{label:"High",variant:"high"},reference:"ISS-322",relationshipCount:3,status:{label:"Todo",variant:"default"},title:"Define the board-server write contract"},{blockerCount:0,due:{label:"Tomorrow",overdue:!1},id:"issue-327",isBlocked:!1,owner:"Unassigned",priority:{label:"Medium",variant:"medium"},reference:"ISS-327",relationshipCount:1,status:{label:"Todo",variant:"default"},title:"Render a compact issue card"}],id:"todo",title:"Todo"},{cardCount:2,cards:[{blockerCount:0,due:{label:"Friday",overdue:!1},id:"issue-318",isBlocked:!1,owner:"R. Lee",priority:{label:"Medium",variant:"medium"},reference:"ISS-318",relationshipCount:0,status:{label:"In progress",variant:"active"},title:"Keep pending edits stable through snapshot refresh"},{blockerCount:0,due:{label:"Next week",overdue:!1},id:"issue-320",isBlocked:!1,owner:"M. Diaz",priority:{label:"Low",variant:"low"},reference:"ISS-320",relationshipCount:1,status:{label:"In progress",variant:"active"},title:"Add separate relation sections to the overlay"}],id:"in-progress",title:"In progress"},{cardCount:1,cards:[{blockerCount:1,due:{label:"Overdue",overdue:!0},id:"issue-319",isBlocked:!0,owner:"A. Patel",priority:{label:"High",variant:"high"},reference:"ISS-319",relationshipCount:1,status:{label:"Blocked",variant:"blocked"},title:"Start the detached Kanban server"}],id:"blocked",title:"Blocked"},{cardCount:2,cards:[{blockerCount:0,due:{label:"Complete",overdue:!1},id:"issue-312",isBlocked:!1,owner:"J. Chen",priority:{label:"Low",variant:"low"},reference:"ISS-312",relationshipCount:0,status:{label:"Done",variant:"default"},title:"Specify optimistic mutation recovery"},{blockerCount:0,due:{label:"Complete",overdue:!1},id:"issue-309",isBlocked:!1,owner:"M. Diaz",priority:{label:"Medium",variant:"medium"},reference:"ISS-309",relationshipCount:2,status:{label:"Done",variant:"default"},title:"Set the shared Kanban token scale"}],id:"done",title:"Done"}];class qn{constructor(){this.card=m(H[0].cards[0])}openCard(){}}class Hn{constructor(){this.column=m({cardCount:H[0].cardCount,id:H[0].id,title:H[0].title})}}let ve=class extends v{constructor(){super(...arguments),this.service=new qn,this.card=H[0].cards[0]}willUpdate(){this.service.card.set(this.card)}render(){return n`<kanban-card></kanban-card>`}};ve.styles=h`
	:host {
		display: block;
	}
	`;Z([w({context:Tt})],ve.prototype,"service",2);Z([at({attribute:!1})],ve.prototype,"card",2);ve=Z([b("kanban-board-showcase-card")],ve);let he=class extends v{constructor(){super(...arguments),this.service=new Hn,this.column=H[0]}willUpdate(){this.service.column.set(this.column)}render(){return n`
		<kanban-column>
			<slot></slot>
		</kanban-column>
		`}};he.styles=h`
	:host {
		display: block;
		min-width: var(--size-112);
	}
	`;Z([w({context:Lt})],he.prototype,"service",2);Z([at({attribute:!1})],he.prototype,"column",2);he=Z([b("kanban-board-showcase-column")],he);let gt=class extends v{renderColumn(e){return n`
		<kanban-board-showcase-column .column=${e}>
			${E(e.cards,t=>n`
			<kanban-board-showcase-card .card=${t}></kanban-board-showcase-card>
			`)}
		</kanban-board-showcase-column>
		`}render(){return n`
		<kanban-board>
			${E(H,e=>this.renderColumn(e))}
		</kanban-board>
		`}};gt.styles=h`
	:host {
		display: block;
		min-width: var(--size-0);
		width: 100%;
	}
	`;gt=Z([b("kanban-board-showcase")],gt);const Vn={description:"A horizontal board layout that composes labelled work columns and cards.",id:"kanban-board",label:"Kanban Board",render:()=>n`<kanban-board-showcase></kanban-board-showcase>`,sectionLabel:"Kanban Board fixture"},Wn={description:"Command controls for primary, secondary, quiet, destructive, and loading actions.",id:"kanban-button",label:"Kanban button",render:()=>n`<kanban-button></kanban-button>`,sectionLabel:"Kanban button fixture"},Zn={description:"Record location trail with an identified current record and narrow-screen overflow behavior.",id:"kanban-breadcrumb-trail",label:"Kanban Breadcrumb trail",render:()=>n`<kanban-breadcrumb-trail></kanban-breadcrumb-trail>`,sectionLabel:"Kanban Breadcrumb trail fixture"},Gn={description:"An accessible card that shows the record state, metadata, and blocked work.",id:"kanban-card",label:"Kanban Card",render:()=>n`<kanban-card></kanban-card>`,sectionLabel:"Kanban Card fixture"},Yn={description:"A compact record metadata summary for a Kanban card, including status, priority, ownership, due state, blockers, and relationship count.",id:"kanban-card-metadata",label:"Kanban Card metadata",render:()=>n`<kanban-card-metadata></kanban-card-metadata>`,sectionLabel:"Kanban Card metadata fixture"},Qn={description:"A labelled Kanban work column that composes accessible cards.",id:"kanban-column",label:"Kanban Column",render:()=>n`
	<kanban-column>
		<kanban-card></kanban-card>
		<kanban-card></kanban-card>
	</kanban-column>
	`,sectionLabel:"Kanban Column fixture"},Jn={description:"A message composer with clear posting state and project visibility guidance.",id:"kanban-comment-composer",label:"Kanban Comment composer",render:()=>n`<kanban-comment-composer></kanban-comment-composer>`,sectionLabel:"Kanban Comment composer fixture"},Xn={description:"A timestamped author message for use in an issue discussion.",id:"kanban-comment-item",label:"Kanban Comment item",render:()=>n`<kanban-comment-item></kanban-comment-item>`,sectionLabel:"Kanban Comment item fixture"},el={description:"An ordered record discussion that shows existing comments or an empty state.",id:"kanban-comment-thread",label:"Kanban Comment thread",render:()=>n`<kanban-comment-thread></kanban-comment-thread>`,sectionLabel:"Kanban Comment thread fixture"},tl={description:"A record table with summaries, scope, status, and explicit open actions.",id:"kanban-entity-table",label:"Kanban Entity table",render:()=>n`<kanban-entity-table></kanban-entity-table>`,sectionLabel:"Kanban Entity table fixture"},rl={description:"A view shell with context, a clear command, and composed entity content.",id:"kanban-entity-view",label:"Kanban Entity view",render:()=>n`
	<kanban-entity-view>
		<div>Plan content</div>
	</kanban-entity-view>
	`,sectionLabel:"Kanban Entity view fixture"},al={description:"A read-only record field for compact values and longer descriptions.",id:"kanban-field-display",label:"Kanban Field display",render:()=>n`<kanban-field-display></kanban-field-display>`,sectionLabel:"Kanban Field display fixture"},il={description:"A labelled native field control that forwards user changes through its render service.",id:"kanban-field-editor",label:"Kanban Field editor",render:()=>n`<kanban-field-editor></kanban-field-editor>`,sectionLabel:"Kanban Field editor fixture"},ol={description:"Compact icon controls for create, close, collapse, overflow, disabled, and loading actions.",id:"kanban-icon-button",label:"Kanban Icon button",render:()=>n`<kanban-icon-button></kanban-icon-button>`,sectionLabel:"Kanban Icon button fixture"},sl={description:"A right-side issue-detail dialog with service-backed visibility, a metadata slot, and a composable content slot.",id:"kanban-issue-overlay",label:"Kanban Issue overlay",render:()=>n`
	<button
		class="issue-overlay-trigger"
		data-action="open-issue-overlay"
		type="button"
	>
		Open issue details
	</button>
	<kanban-issue-overlay>
		<span slot="metadata">High priority</span>
		<section aria-labelledby="issue-overlay-relationships">
			<h3 id="issue-overlay-relationships">Relationships</h3>
			<p>Editable Kanban board blocks Start detached Kanban server.</p>
		</section>
	</kanban-issue-overlay>
	`,sectionLabel:"Kanban Issue overlay fixture"},nl={description:"A native keyboard-focus preview with enabled, linked, and disabled controls.",id:"kanban-keyboard-focus",label:"Kanban Keyboard focus",render:()=>n`<kanban-keyboard-focus></kanban-keyboard-focus>`,sectionLabel:"Kanban Keyboard focus fixture"},ll={description:"A service-driven small-screen navigation drawer with project and initiative choices.",id:"kanban-mobile-navigation-drawer",label:"Kanban Mobile navigation drawer",render:()=>n`
	<button
		class="mobile-navigation-drawer-trigger"
		data-action="open-mobile-navigation-drawer"
		type="button"
	>
		Open navigation
	</button>
	<kanban-mobile-navigation-drawer></kanban-mobile-navigation-drawer>
	`,sectionLabel:"Kanban Mobile navigation drawer fixture"},cl={description:"Nested project, epic, initiative, and record navigation with service-owned expansion.",id:"kanban-navigation-tree",label:"Kanban Navigation tree",render:()=>n`<kanban-navigation-tree></kanban-navigation-tree>`,sectionLabel:"Kanban Navigation tree fixture"};var dl=Object.getOwnPropertyDescriptor,ul=(e,t,a,i)=>{for(var r=i>1?void 0:i?dl(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=s(r)||r);return r};let yt=class extends v{constructor(){super(...arguments),this.handleOpenInitiative=e=>{this.forwardIntent(e,"kanban-overview-open-initiative")},this.handleOpenIssue=e=>{this.forwardIntent(e,"kanban-overview-open-issue")},this.handleCloseInitiative=e=>{this.forwardIntent(e,"kanban-overview-close-initiative")},this.handleCloseIssue=e=>{this.forwardIntent(e,"kanban-overview-close-issue")}}connectedCallback(){super.connectedCallback(),this.addEventListener("kanban-app-shell-open-initiative",this.handleOpenInitiative),this.addEventListener("kanban-app-shell-open-issue",this.handleOpenIssue),this.addEventListener("kanban-initiative-overlay-close",this.handleCloseInitiative),this.addEventListener("kanban-issue-overlay-close",this.handleCloseIssue)}disconnectedCallback(){this.removeEventListener("kanban-app-shell-open-initiative",this.handleOpenInitiative),this.removeEventListener("kanban-app-shell-open-issue",this.handleOpenIssue),this.removeEventListener("kanban-initiative-overlay-close",this.handleCloseInitiative),this.removeEventListener("kanban-issue-overlay-close",this.handleCloseIssue),super.disconnectedCallback()}forwardIntent(e,t){e.stopPropagation(),this.dispatchEvent(new CustomEvent(t,{bubbles:!0,composed:!0,detail:e.detail}))}render(){return n`
		<section aria-label="Kanban overview">
			<slot name="main"></slot>
			<slot name="initiative-overlay"></slot>
			<slot name="issue-overlay"></slot>
		</section>
		`}};yt.styles=h`
	:host {
		display: block;
	}
	`;yt=ul([b("kanban-overview")],yt);const vl={initiativeOverlayLabel:"Initiative details",initiativeOverlayText:"Editable Kanban board",mainContent:"Plan content"};function hl(){return vl}const ht=hl(),bl={description:"A slot-based shell that coordinates the main view with initiative and issue overlays.",id:"kanban-overview",label:"Kanban Overview",render:()=>n`
	<kanban-overview>
		<kanban-entity-view slot="main">
			<div>${ht.mainContent}</div>
		</kanban-entity-view>
		<aside
			aria-label=${ht.initiativeOverlayLabel}
			slot="initiative-overlay"
		>
			${ht.initiativeOverlayText}
		</aside>
		<kanban-issue-overlay slot="issue-overlay"></kanban-issue-overlay>
	</kanban-overview>
	`,sectionLabel:"Kanban Overview fixture"},pl={description:"A consistent priority label for cards, tables, and record detail.",id:"kanban-priority-badge",label:"Kanban Priority badge",render:()=>n`<kanban-priority-badge></kanban-priority-badge>`,sectionLabel:"Kanban Priority badge fixture"},fl={description:"An anchored action menu for issue commands.",id:"kanban-popover-menu",label:"Kanban Popover menu",render:()=>n`<kanban-popover-menu></kanban-popover-menu>`,sectionLabel:"Kanban Popover menu fixture"},ml={description:"A record reference, title, metadata, and owner for entity detail views.",id:"kanban-record-summary",label:"Kanban Record summary",render:()=>n`<kanban-record-summary></kanban-record-summary>`,sectionLabel:"Kanban Record summary fixture"},gl={description:"A record title, commands, search, filtering, and Board or Table view selection.",id:"kanban-record-toolbar",label:"Kanban Record toolbar",render:()=>n`<kanban-record-toolbar></kanban-record-toolbar>`,sectionLabel:"Kanban Record toolbar fixture"},yl={description:"An ordered set of records related to the active entity, with an empty state when no links exist.",id:"kanban-relationship-list",label:"Kanban Relationship list",render:()=>n`<kanban-relationship-list></kanban-relationship-list>`,sectionLabel:"Kanban Relationship list fixture"},wl={description:"A labeled status selector with an anchored Popover listbox and keyboard behavior.",id:"kanban-select-menu",label:"Kanban select menu",render:()=>n`<kanban-select-menu></kanban-select-menu>`,sectionLabel:"Kanban select menu fixture"},xl={description:"A collapsible layout shell for project and initiative navigation.",id:"kanban-sidebar",label:"Kanban Sidebar",render:()=>n`
	<kanban-sidebar>
		<nav aria-label="Sidebar navigation">
			<strong>Portable Kanban design system</strong>
			<ul>
				<li>Component showcase</li>
				<li>Board read path</li>
			</ul>
		</nav>
	</kanban-sidebar>
	`,sectionLabel:"Kanban Sidebar fixture"},$l={description:"A compact native keyboard shortcut label.",id:"kanban-shortcut-hint",label:"Kanban Shortcut hint",render:()=>n`<kanban-shortcut-hint></kanban-shortcut-hint>`,sectionLabel:"Kanban Shortcut hint fixture"},kl={description:"Loading placeholders for card, table, and record-panel layouts.",id:"kanban-skeleton",label:"Kanban Skeleton",render:()=>n`<kanban-skeleton></kanban-skeleton>`,sectionLabel:"Kanban Skeleton fixture"},zl={description:"Compact status labels for active, blocked, muted, and default work states.",id:"kanban-status-badge",label:"Kanban Status badge",render:()=>n`<kanban-status-badge></kanban-status-badge>`,sectionLabel:"Kanban Status badge fixture"},Cl={description:"Entity view selection with an active tab state and horizontal narrow-screen overflow.",id:"kanban-tabs",label:"Kanban Tabs",render:()=>n`<kanban-tabs></kanban-tabs>`,sectionLabel:"Kanban Tabs fixture"},Sl={description:"Polite feedback that shows when a record has pending local changes.",id:"kanban-unsaved-changes",label:"Kanban Unsaved changes",render:()=>n`<kanban-unsaved-changes></kanban-unsaved-changes>`,sectionLabel:"Kanban Unsaved changes fixture"},wt=[Fn,Kn,Mn,Vn,Wn,Zn,Gn,Yn,Qn,Cl,Jn,Xn,el,tl,rl,al,il,ol,sl,nl,ll,cl,bl,pl,fl,ml,gl,yl,wl,xl,$l,kl,zl,Sl];function xt(e){return wt.find(t=>t.id===e)}var _l=Object.defineProperty,Ol=Object.getOwnPropertyDescriptor,x=(e,t,a,i)=>{for(var r=i>1?void 0:i?Ol(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=(i?s(t,a,r):s(r))||r);return i&&r&&_l(t,a,r),r};let f=class extends v{constructor(){super(...arguments),this.activityEventFixtureService=Go(),this.activityTimelineFixtureService=Jo(),this.appShellFixtureService=ts(),this.boardFixtureService=is(),this.buttonFixtureService=ns(),this.breadcrumbTrailFixtureService=ds(),this.cardFixtureService=hs(),this.cardMetadataFixtureService=fs(),this.columnFixtureService=ys(),this.tabsFixtureService=Dn(),this.commentComposerFixtureService=$s(),this.commentFixtureService=Cs(),this.commentThreadFixtureService=Os(),this.entityTableFixtureService=As(),this.entityViewFixtureService=Ls(),this.fieldDisplayFixtureService=js(),this.fieldEditorFixtureService=Ks(),this.iconButtonFixtureService=Vs(),this.issueOverlayFixtureService=Gs(),this.keyboardFocusFixtureService=Us(),this.mobileNavigationDrawerFixtureService=tn(),this.navigationTreeFixtureService=Js(),this.priorityBadgeFixtureService=on(),this.popoverMenuFixtureService=ln(),this.recordSummaryFixtureService=un(),this.recordToolbarFixtureService=bn(),this.relationshipListFixtureService=mn(),this.selectMenuFixtureService=wn(),this.sidebarFixtureService=kn(),this.shortcutHintFixtureService=Sn(),this.skeletonFixtureService=En(),this.statusBadgeFixtureService=In(),this.unsavedChangesFixtureService=Nn()}handleNavigation(e){const t=e.currentTarget;e.preventDefault(),this.dispatchEvent(new CustomEvent("kanban-navigate",{bubbles:!0,composed:!0,detail:{href:t.href}}))}handleStageClick(e){const t=e.target;t instanceof HTMLElement&&(t.closest("[data-action=open-issue-overlay]")&&this.issueOverlayFixtureService.open(),t.closest("[data-action=open-mobile-navigation-drawer]")&&this.mobileNavigationDrawerFixtureService.open())}getSectionLabel(){const e=this.getSelectedCase();return e?e.sectionLabel:"Component catalog"}getCaptionDescription(){const e=this.getSelectedCase();return e?e.description:"Use the component rail to inspect each registered Kanban element in isolation."}getCaptionTitle(){const e=this.getSelectedCase();return e?e.label:"Component catalog"}getNavigationClass(e){return O({"is-active":this.componentId===e})}getNavigationState(e){return this.componentId===e?"page":"false"}getSelectedCase(){return xt(this.componentId)}getStageClass(){return O({"component-stage":!0,"is-catalog":this.componentId===void 0})}renderSelectedCase(e){const t=xt(e);return t===void 0?n``:t.render()}render(){return n`
		<nav
			aria-label="Component selector"
			class="component-rail"
		>
			<div class="rail-title">
				<span aria-hidden="true" class="rail-mark">A</span>
				<span>Concept A</span>
			</div>
			<section
				aria-labelledby="registered-components"
				class="rail-group"
			>
				<h2 id="registered-components">Registered components</h2>
				${E(wt,e=>n`
				<a
					aria-current=${this.getNavigationState(e.id)}
					class=${this.getNavigationClass(e.id)}
					href=${`/components/${e.id}`}
					@click=${this.handleNavigation}
				>
					${e.label}
				</a>
				`)}
			</section>
		</nav>
		<main class="component-workspace">
			<section class="component-draft">
				<header class="draft-caption">
					<span>Concept A component draft</span>
					<h1>${this.getCaptionTitle()}</h1>
					<p>${this.getCaptionDescription()}</p>
				</header>
				<section
					aria-label=${this.getSectionLabel()}
					class=${this.getStageClass()}
					@click=${this.handleStageClick}
				>
				${D(this.componentId,e=>this.renderSelectedCase(e),()=>E(wt,e=>n`
					<article class="component-preview">
						<h2>${e.label}</h2>
						${e.render()}
					</article>
					`))}
				</section>
			</section>
		</main>
		`}};f.styles=h`
	:host {
		background: var(--color-surface-canvas);
		color: var(--color-text-primary);
		display: block;
		font-family: var(--font-family-ui);
		height: 100dvh;
		overflow: hidden;
	}

	.component-rail {
		background: var(--color-surface-sidebar);
		box-sizing: border-box;
		color: var(--color-text-inverse);
		inset: var(--size-0) auto var(--size-0) var(--size-0);
		overflow-y: auto;
		padding: var(--size-12) var(--size-7);
		position: fixed;
		width: var(--size-104);
		z-index: 1;
	}

	.rail-title {
		align-items: center;
		display: flex;
		font-size: var(--font-size-brand);
		font-weight: var(--font-weight-heavy);
		gap: var(--size-5);
		letter-spacing: var(--letter-spacing-brand);
		padding: var(--size-0) var(--size-4) var(--size-11);
		text-transform: uppercase;
	}

	.rail-mark {
		align-items: center;
		background: var(--color-accent);
		border-radius: var(--radius-control);
		color: var(--color-surface-sidebar);
		display: inline-flex;
		font-size: var(--font-size-meta);
		height: var(--size-13);
		justify-content: center;
		width: var(--size-13);
	}

	.rail-group {
		border-top: var(--border-width) solid var(--color-border-sidebar);
		display: grid;
		gap: var(--size-2);
		margin: var(--size-0);
		padding: var(--size-7) var(--size-0) var(--size-0);
	}

	.rail-group h2 {
		color: var(--color-text-tertiary);
		font-size: var(--font-size-label);
		font-weight: var(--font-weight-heavy);
		letter-spacing: var(--letter-spacing-label);
		margin: var(--size-0) var(--size-0) var(--size-2);
		padding: var(--size-0) var(--size-4);
		text-transform: uppercase;
	}

	.rail-group a {
		border-radius: var(--radius-control);
		color: var(--color-text-inverse-muted);
		font-size: var(--font-size-control);
		font-weight: var(--font-weight-strong);
		line-height: var(--line-height-ui);
		padding: var(--size-5) var(--size-4);
		text-decoration: none;
	}

	.rail-group a:hover {
		background: var(--color-surface-sidebar-hover);
		color: var(--color-surface-panel);
	}

	.rail-group a.is-active {
		background: var(--color-surface-sidebar-selected);
		color: var(--color-surface-panel);
	}

	.rail-group a:focus-visible {
		outline: var(--size-1) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}

	.component-workspace {
		box-sizing: border-box;
		height: 100%;
		margin-left: var(--size-104);
		min-width: 0;
		overflow-y: auto;
	}

	.component-draft {
		align-items: center;
		background: var(--color-surface-preview);
		box-sizing: border-box;
		display: grid;
		min-height: 100%;
		padding: var(--size-26) var(--size-12);
	}

	.draft-caption,
	.component-stage {
		width: min(var(--size-560), 100%);
	}

	.draft-caption {
		color: var(--color-text-secondary);
		margin-bottom: var(--size-9);
	}

	.draft-caption > span {
		color: var(--color-text-secondary);
		font-size: var(--font-size-meta);
		font-weight: var(--font-weight-heavy);
		letter-spacing: var(--letter-spacing-label);
		text-transform: uppercase;
	}

	.draft-caption h1 {
		color: var(--color-text-primary);
		font-family: var(--font-family-display);
		font-size: var(--font-size-display);
		font-weight: var(--font-weight-display);
		letter-spacing: var(--size-0);
		line-height: var(--line-height-tight);
		margin: var(--size-2) var(--size-0);
	}

	.draft-caption p {
		font-size: var(--font-size-body);
		line-height: var(--line-height-body);
		margin: var(--size-0);
		max-width: 68ch;
	}

	.component-stage {
		align-items: center;
		background: var(--color-surface-canvas);
		border: var(--border-width) solid var(--color-border-preview);
		border-radius: var(--radius-panel);
		box-shadow: var(--shadow-preview);
		box-sizing: border-box;
		display: grid;
		gap: var(--size-12);
		min-height: var(--size-150);
		padding: var(--size-12);
	}

	.component-stage:not(.is-catalog) {
		justify-items: stretch;
	}

	.component-stage.is-catalog {
		align-items: stretch;
		grid-template-columns: repeat(auto-fit, minmax(var(--size-140), 1fr));
	}

	.issue-overlay-trigger {
		background: var(--color-accent);
		border: var(--border-width) solid var(--color-accent);
		border-radius: var(--radius-control);
		color: var(--color-surface-sidebar);
		cursor: pointer;
		font: inherit;
		font-weight: var(--font-weight-strong);
		padding: var(--size-5) var(--size-8);
	}

	.issue-overlay-trigger:hover {
		background: var(--color-accent-secondary);
		border-color: var(--color-accent-secondary);
	}

	.issue-overlay-trigger:focus-visible {
		outline: var(--size-2) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}

	.mobile-navigation-drawer-trigger {
		background: var(--color-accent);
		border: var(--border-width) solid var(--color-accent);
		border-radius: var(--radius-control);
		color: var(--color-surface-sidebar);
		cursor: pointer;
		font: inherit;
		font-weight: var(--font-weight-strong);
		padding: var(--size-5) var(--size-8);
	}

	.mobile-navigation-drawer-trigger:hover {
		background: var(--color-accent-secondary);
		border-color: var(--color-accent-secondary);
	}

	.mobile-navigation-drawer-trigger:focus-visible {
		outline: var(--size-2) solid var(--color-accent-secondary);
		outline-offset: var(--size-1);
	}

	.component-preview {
		background: var(--color-surface-canvas);
		border: var(--border-width) solid var(--color-border-preview);
		border-radius: var(--radius-panel);
		display: grid;
		gap: var(--size-8);
		padding: var(--size-8);
	}

	.component-preview h2 {
		color: var(--color-text-secondary);
		font-size: var(--font-size-label);
		font-weight: var(--font-weight-heavy);
		letter-spacing: var(--letter-spacing-label);
		margin: var(--size-0);
		text-transform: uppercase;
	}

	@media (max-width: 47.5rem) {
		:host {
			height: auto;
			overflow: visible;
		}

		.component-rail {
			inset: auto;
			padding: var(--size-8);
			position: static;
			width: auto;
		}

		.rail-title {
			padding-bottom: var(--size-8);
		}

		.rail-group {
			grid-template-columns: repeat(auto-fit, minmax(var(--size-80), 1fr));
		}

		.rail-group h2 {
			grid-column: 1 / -1;
		}

		.component-workspace {
			height: auto;
			margin-left: 0;
			overflow: visible;
		}

		.component-draft {
			align-items: start;
			min-height: 100vh;
			padding: var(--size-18) var(--size-9);
		}
	}

	@media (max-width: 31.25rem) {
		.component-stage {
			padding: var(--size-6);
		}

		.component-stage.is-catalog {
			grid-template-columns: 1fr;
		}
	}
	`;x([w({context:xr})],f.prototype,"activityEventFixtureService",2);x([w({context:kr})],f.prototype,"activityTimelineFixtureService",2);x([w({context:Cr})],f.prototype,"appShellFixtureService",2);x([w({context:_r})],f.prototype,"boardFixtureService",2);x([w({context:Er})],f.prototype,"buttonFixtureService",2);x([w({context:Ar})],f.prototype,"breadcrumbTrailFixtureService",2);x([w({context:Tt})],f.prototype,"cardFixtureService",2);x([w({context:Lr})],f.prototype,"cardMetadataFixtureService",2);x([w({context:Lt})],f.prototype,"columnFixtureService",2);x([w({context:za})],f.prototype,"tabsFixtureService",2);x([w({context:jr})],f.prototype,"commentComposerFixtureService",2);x([w({context:Nr})],f.prototype,"commentFixtureService",2);x([w({context:Kr})],f.prototype,"commentThreadFixtureService",2);x([w({context:Br})],f.prototype,"entityTableFixtureService",2);x([w({context:qr})],f.prototype,"entityViewFixtureService",2);x([w({context:Vr})],f.prototype,"fieldDisplayFixtureService",2);x([w({context:Zr})],f.prototype,"fieldEditorFixtureService",2);x([w({context:Yr})],f.prototype,"iconButtonFixtureService",2);x([w({context:Jr})],f.prototype,"issueOverlayFixtureService",2);x([w({context:ea})],f.prototype,"keyboardFocusFixtureService",2);x([w({context:ra})],f.prototype,"mobileNavigationDrawerFixtureService",2);x([w({context:ia})],f.prototype,"navigationTreeFixtureService",2);x([w({context:sa})],f.prototype,"priorityBadgeFixtureService",2);x([w({context:na})],f.prototype,"popoverMenuFixtureService",2);x([w({context:ca})],f.prototype,"recordSummaryFixtureService",2);x([w({context:ua})],f.prototype,"recordToolbarFixtureService",2);x([w({context:ha})],f.prototype,"relationshipListFixtureService",2);x([w({context:ba})],f.prototype,"selectMenuFixtureService",2);x([w({context:fa})],f.prototype,"sidebarFixtureService",2);x([w({context:ga})],f.prototype,"shortcutHintFixtureService",2);x([w({context:wa})],f.prototype,"skeletonFixtureService",2);x([w({context:$a})],f.prototype,"statusBadgeFixtureService",2);x([w({context:Sa})],f.prototype,"unsavedChangesFixtureService",2);x([at({type:String})],f.prototype,"componentId",2);f=x([b("kanban-showcase")],f);const El="/__agent_logbook/kanban/discovery";class Pl{constructor(t){this.fetcher=t,this.discovery=m({state:"loading",projects:[],selectedProjectId:null,selectedBoardId:null})}async load(){this.discovery.set({state:"loading",projects:[],selectedProjectId:null,selectedBoardId:null});try{const t=await this.fetcher(El);if(!t.ok)throw new Error(`Discovery request failed with status ${t.status}.`);const{projects:a}=await t.json(),i=a[0],r=i?.boards[0];if(i===void 0||r===void 0)throw new Error("Discovery response did not include a project board.");this.discovery.set({state:"ready",projects:a,selectedProjectId:i.id,selectedBoardId:r.id})}catch(t){this.discovery.set({state:"error",projects:[],selectedProjectId:null,selectedBoardId:null,message:t instanceof Error?t.message:"Discovery request failed."})}}selectProject(t){const a=this.discovery.get();if(a.state!=="ready")return;const i=a.projects.find(o=>o.id===t),r=i?.boards[0];i===void 0||r===void 0||this.discovery.set({...a,selectedProjectId:i.id,selectedBoardId:r.id})}selectBoard(t){const a=this.discovery.get();a.state!=="ready"||!a.projects.find(r=>r.id===a.selectedProjectId)?.boards.some(r=>r.id===t)||this.discovery.set({...a,selectedBoardId:t})}}var Al=Object.getOwnPropertyDescriptor,Il=(e,t,a,i)=>{for(var r=i>1?void 0:i?Al(t,a):t,o=e.length-1,s;o>=0;o--)(s=e[o])&&(r=s(r)||r);return r};const G=m(window.location.pathname);function sr(e){if(e==="/")return{kind:"board"};if(e==="/components")return{kind:"showcase"};if(e.startsWith("/components/")){const t=e.slice(12);return xt(t)?{componentId:t,kind:"showcase"}:{componentId:t,kind:"showcase-not-found"}}return{kind:"board"}}let $t=class extends $(v){constructor(){super(),this.handlePopState=()=>{G.set(window.location.pathname)},this.discoveryService=new Pl(e=>fetch(e))}connectedCallback(){super.connectedCallback(),G.set(window.location.pathname),window.addEventListener("popstate",this.handlePopState),sr(G.get()).kind==="board"&&this.discoveryService.load()}disconnectedCallback(){window.removeEventListener("popstate",this.handlePopState),super.disconnectedCallback()}handleNavigation(e){const t=e.currentTarget;e.preventDefault(),window.history.pushState({},"",t.href),G.set(window.location.pathname)}handleKanbanNavigation(e){window.history.pushState({},"",e.detail.href),G.set(window.location.pathname)}handleBoardSelection(e){const t=e.currentTarget;this.discoveryService.selectBoard(t.value),this.requestUpdate()}handleProjectSelection(e){const t=e.currentTarget;this.discoveryService.selectProject(t.value),this.requestUpdate()}renderBoard(e){if(e.state==="loading")return n`
				<main class="board-shell">
					<header>
						<h1>Kanban board</h1>
						<a
							@click=${this.handleNavigation}
							href="/components"
						>
							Components
						</a>
					</header>
					<section aria-label="Board">
						<p role="status">Loading boards.</p>
					</section>
				</main>
				`;if(e.state==="error")return n`
				<main class="board-shell">
					<header>
						<h1>Kanban board</h1>
						<a
							@click=${this.handleNavigation}
							href="/components"
						>
							Components
						</a>
					</header>
					<section aria-label="Board">
						<p role="alert">${e.message}</p>
					</section>
				</main>
				`;const t=e.projects.find(a=>a.id===e.selectedProjectId);return t===void 0?n``:n`
				<main class="board-shell">
					<header>
						<h1>Kanban board</h1>
						<a
							@click=${this.handleNavigation}
							href="/components"
						>
							Components
						</a>
					</header>
					<section aria-label="Board">
						<label>
							Project
							<select
								name="project"
								.value=${e.selectedProjectId}
								@change=${this.handleProjectSelection}
							>
								${E(e.projects,a=>n`
								<option
									.selected=${a.id===e.selectedProjectId}
									value=${a.id}
								>
									${a.name}
								</option>
								`)}
							</select>
						</label>
						<label>
							Board
							<select
								name="board"
								.value=${e.selectedBoardId}
								@change=${this.handleBoardSelection}
							>
								${it(t.boards,a=>a.id,a=>n`
								<option
									.selected=${a.id===e.selectedBoardId}
									value=${a.id}
								>
									${a.name}
								</option>
								`)}
							</select>
						</label>
					</section>
				</main>
			`}render(){const e=sr(G.get()),t=this.discoveryService.discovery.get();return be(e.kind,[["board",()=>this.renderBoard(t)],["showcase",()=>n`
					<kanban-showcase
						.componentId=${e.componentId}
						@kanban-navigate=${this.handleKanbanNavigation}
					></kanban-showcase>
				`],["showcase-not-found",()=>n`
				<main class="not-found">
					<h1>Component unavailable</h1>
					<p>${e.componentId} is not in the component catalog.</p>
					<a
						@click=${this.handleNavigation}
						href="/components"
					>
						Return to components
					</a>
				</main>
				`]])}};$t.styles=h`
	:host {
		display: block;
		min-height: 100vh;
	}

	.board-shell,
	.not-found {
		background: var(--color-surface-canvas);
		color: var(--color-text-primary);
		font-family: var(--font-family-ui);
		min-height: 100vh;
		padding: var(--size-12);
	}

	.board-shell header {
		align-items: center;
		display: flex;
		justify-content: space-between;
	}

	.board-shell h1,
	.not-found h1 {
		font-family: var(--font-family-display);
		font-size: var(--font-size-display);
		font-weight: var(--font-weight-display);
		line-height: var(--line-height-tight);
		margin: var(--size-0);
	}

	.board-shell a,
	.not-found a {
		color: var(--color-status-success-text);
		font-weight: var(--font-weight-strong);
	}

	.board-shell section {
		background: var(--color-surface-panel);
		border: var(--border-width) solid var(--color-border-subtle);
		border-radius: var(--radius-panel);
		margin-top: var(--size-16);
		min-height: var(--size-125);
		padding: var(--size-12);
	}
	`;$t=Il([b("kanban-app")],$t);const Tl=document.querySelector("#app");Tl?.replaceChildren(document.createElement("kanban-app"));
