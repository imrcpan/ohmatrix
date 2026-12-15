/**
 * The texts of the site, in the languages the app speaks. The site keeps its own copies: it does not read the
 * app's catalogs, so that a change here cannot break the app, and the other way round. A text that a language
 * lacks would fall back to English (the type keeps them complete for now).
 */

export type LangId = "en" | "zh-CN" | "zh-TW" | "es" | "fr" | "de" | "pt" | "it" | "ru" | "ja" | "ko" | "hi" | "bn" | "id";

export interface SiteText {
  nav: {
    features: string;
    platforms: string;
    source: string;
    get: string;
    language: string;
    theme: string;
  };
  hero: {
    title: string;
    intro: string;
    get: string;
    github: string;
    web: string;
  };
  features: {
    title: string;
    items: { title: string; body: string }[];
  };
  platforms: {
    title: string;
    available: string;
    planned: string;
  };
  footer: {
    source: string;
    license: string;
  };
}

/** Each language by its own name, as the languages.toml of the app lists them. */
export const LANGUAGES: readonly { id: LangId; label: string }[] = [
  { id: "en", label: "English" },
  { id: "zh-CN", label: "简体中文" },
  { id: "zh-TW", label: "繁體中文" },
  { id: "es", label: "Español" },
  { id: "fr", label: "Français" },
  { id: "de", label: "Deutsch" },
  { id: "pt", label: "Português" },
  { id: "it", label: "Italiano" },
  { id: "ru", label: "Русский" },
  { id: "ja", label: "日本語" },
  { id: "ko", label: "한국어" },
  { id: "hi", label: "हिन्दी" },
  { id: "bn", label: "বাংলা" },
  { id: "id", label: "Bahasa Indonesia" },
];

/**
 * The language for the tags of the browser (`fr-CA`, `zh-Hant-HK`, `pt_BR`): the one of the same language, else
 * English. Chinese is split by script or region, as in the app.
 */
export function detectLanguage(tags: readonly string[]): LangId {
  for (const tag of tags) {
    const parts = (tag ?? "").toLowerCase().replace(/_/g, "-").split("-");
    const language = parts[0] ?? "";
    if (language === "zh") {
      const traditional = parts.includes("hant") || parts.some((p) => p === "tw" || p === "hk" || p === "mo");
      return traditional ? "zh-TW" : "zh-CN";
    }
    const id = language === "in" ? "id" : language;
    const hit = LANGUAGES.find((l) => l.id === id);
    if (hit != null) return hit.id;
  }
  return "en";
}

export const TEXT: Record<LangId, SiteText> = {
  en: {
    nav: {
      features: "Features",
      platforms: "Platforms",
      source: "GitHub",
      get: "Get the app",
      language: "Language",
      theme: "Theme",
    },
    hero: {
      title: "A beautiful Matrix client",
      intro: "Private, Encrypted, Freedom, Open-Source",
      get: "Get the app",
      github: "View on GitHub",
      web: "Open Web App",
    },
    features: {
      title: "Features",
      items: [
        {
          title: "Private by default",
          body: "End-to-end encryption in direct chats and rooms, with device verification and a recovery key.",
        },
        {
          title: "Calls",
          body: "One-to-one voice and video calls, between the phone and the browser.",
        },
        {
          title: "Made for conversation",
          body: "Replies, reactions, edits, pins, forwarding, voice messages, stickers and link previews.",
        },
        {
          title: "Spaces and rooms",
          body: "Group your rooms into spaces, manage members and permissions, and search across your history.",
        },
        {
          title: "Your language",
          body: "The app speaks 14 languages, with light and dark themes and an accent colour of your choice.",
        },
        {
          title: "Open and yours",
          body: "Free software under the GPL-3.0. Use any Matrix server, including your own. No lock-in.",
        },
      ],
    },
    platforms: {
      title: "Multiplatform Support",
      available: "Available",
      planned: "Planned",
    },
    footer: {
      source: "Source code on GitHub",
      license: "OhMatrix is free software, released under the GNU GPL v3. Matrix is an open standard of the Matrix.org Foundation.",
    },
  },

  "zh-CN": {
    nav: {
      features: "功能",
      platforms: "平台",
      source: "GitHub",
      get: "获取应用",
      language: "语言",
      theme: "主题",
    },
    hero: {
      title: "一个漂亮的 Matrix 客户端",
      intro: "私密、加密、自由、开源",
      get: "获取应用",
      github: "在 GitHub 上查看",
      web: "打开网页版",
    },
    features: {
      title: "功能",
      items: [
        {
          title: "默认私密",
          body: "私聊与房间均支持端到端加密，并提供设备验证和恢复密钥。",
        },
        {
          title: "通话",
          body: "手机与浏览器之间的一对一语音和视频通话。",
        },
        {
          title: "为聊天而生",
          body: "回复、表情回应、编辑、置顶、转发、语音消息、贴纸和链接预览。",
        },
        {
          title: "空间与房间",
          body: "将房间归入空间，管理成员与权限，并在全部历史中搜索。",
        },
        {
          title: "你的语言",
          body: "应用支持 14 种语言，提供亮色与暗色主题，并可自选强调色。",
        },
        {
          title: "开放且属于你",
          body: "基于 GPL-3.0 的自由软件。可使用任意 Matrix 服务器，包括你自己的。不被锁定。",
        },
      ],
    },
    platforms: {
      title: "多平台支持",
      available: "可用",
      planned: "计划中",
    },
    footer: {
      source: "源代码在 GitHub 上",
      license: "OhMatrix 是自由软件，以 GNU GPL v3 发布。Matrix 是 Matrix.org 基金会的开放标准。",
    },
  },

  "zh-TW": {
    nav: {
      features: "功能",
      platforms: "平台",
      source: "GitHub",
      get: "取得應用程式",
      language: "語言",
      theme: "主題",
    },
    hero: {
      title: "一個漂亮的 Matrix 用戶端",
      intro: "私密、加密、自由、開源",
      get: "取得應用程式",
      github: "在 GitHub 上查看",
      web: "開啟網頁版",
    },
    features: {
      title: "功能",
      items: [
        {
          title: "預設私密",
          body: "私聊與房間皆支援端對端加密，並提供裝置驗證與復原金鑰。",
        },
        {
          title: "通話",
          body: "手機與瀏覽器之間的一對一語音與視訊通話。",
        },
        {
          title: "為聊天而生",
          body: "回覆、表情回應、編輯、置頂、轉寄、語音訊息、貼圖與連結預覽。",
        },
        {
          title: "空間與房間",
          body: "將房間歸入空間，管理成員與權限，並在全部歷史中搜尋。",
        },
        {
          title: "你的語言",
          body: "應用程式支援 14 種語言，提供亮色與暗色主題，並可自選強調色。",
        },
        {
          title: "開放且屬於你",
          body: "基於 GPL-3.0 的自由軟體。可使用任意 Matrix 伺服器，包括你自己的。不被鎖定。",
        },
      ],
    },
    platforms: {
      title: "多平台支援",
      available: "可用",
      planned: "計畫中",
    },
    footer: {
      source: "原始碼在 GitHub 上",
      license: "OhMatrix 是自由軟體，以 GNU GPL v3 發布。Matrix 是 Matrix.org 基金會的開放標準。",
    },
  },

  es: {
    nav: {
      features: "Funciones",
      platforms: "Plataformas",
      source: "GitHub",
      get: "Descargar",
      language: "Idioma",
      theme: "Tema",
    },
    hero: {
      title: "Un bonito cliente de Matrix",
      intro: "Privado, cifrado, libre y de código abierto",
      get: "Descargar",
      github: "Ver en GitHub",
      web: "Abrir la app web",
    },
    features: {
      title: "Funciones",
      items: [
        {
          title: "Privado por defecto",
          body: "Cifrado de extremo a extremo en chats y salas, con verificación de dispositivos y clave de recuperación.",
        },
        {
          title: "Llamadas",
          body: "Llamadas de voz y vídeo uno a uno, entre el teléfono y el navegador.",
        },
        {
          title: "Hecho para conversar",
          body: "Respuestas, reacciones, ediciones, fijados, reenvíos, mensajes de voz, stickers y vistas previas de enlaces.",
        },
        {
          title: "Espacios y salas",
          body: "Agrupa tus salas en espacios, gestiona miembros y permisos y busca en todo tu historial.",
        },
        {
          title: "Tu idioma",
          body: "La aplicación habla 14 idiomas, con temas claro y oscuro y el color de acento que elijas.",
        },
        {
          title: "Abierto y tuyo",
          body: "Software libre bajo la GPL-3.0. Usa cualquier servidor Matrix, incluido el tuyo. Sin ataduras.",
        },
      ],
    },
    platforms: {
      title: "Compatibilidad multiplataforma",
      available: "Disponible",
      planned: "Previsto",
    },
    footer: {
      source: "Código fuente en GitHub",
      license: "OhMatrix es software libre, publicado bajo la GNU GPL v3. Matrix es un estándar abierto de la Fundación Matrix.org.",
    },
  },

  fr: {
    nav: {
      features: "Fonctionnalités",
      platforms: "Plateformes",
      source: "GitHub",
      get: "Télécharger",
      language: "Langue",
      theme: "Thème",
    },
    hero: {
      title: "Un beau client Matrix",
      intro: "Privé, chiffré, libre et open source",
      get: "Télécharger",
      github: "Voir sur GitHub",
      web: "Ouvrir l'app web",
    },
    features: {
      title: "Fonctionnalités",
      items: [
        {
          title: "Privé par défaut",
          body: "Chiffrement de bout en bout dans les discussions et les salons, avec vérification des appareils et clé de récupération.",
        },
        {
          title: "Appels",
          body: "Appels audio et vidéo en tête-à-tête, entre le téléphone et le navigateur.",
        },
        {
          title: "Pensé pour la conversation",
          body: "Réponses, réactions, modifications, épingles, transferts, messages vocaux, autocollants et aperçus de liens.",
        },
        {
          title: "Espaces et salons",
          body: "Regroupez vos salons en espaces, gérez les membres et les permissions, et recherchez dans tout votre historique.",
        },
        {
          title: "Votre langue",
          body: "L'application parle 14 langues, avec des thèmes clair et sombre et la couleur d'accent de votre choix.",
        },
        {
          title: "Ouvert et à vous",
          body: "Logiciel libre sous GPL-3.0. Utilisez n'importe quel serveur Matrix, y compris le vôtre. Sans verrouillage.",
        },
      ],
    },
    platforms: {
      title: "Prise en charge multiplateforme",
      available: "Disponible",
      planned: "Prévu",
    },
    footer: {
      source: "Code source sur GitHub",
      license: "OhMatrix est un logiciel libre, publié sous la GNU GPL v3. Matrix est un standard ouvert de la Fondation Matrix.org.",
    },
  },

  de: {
    nav: {
      features: "Funktionen",
      platforms: "Plattformen",
      source: "GitHub",
      get: "App holen",
      language: "Sprache",
      theme: "Design",
    },
    hero: {
      title: "Ein schöner Matrix-Client",
      intro: "Privat, verschlüsselt, frei und quelloffen",
      get: "App holen",
      github: "Auf GitHub ansehen",
      web: "Web-App öffnen",
    },
    features: {
      title: "Funktionen",
      items: [
        {
          title: "Standardmäßig privat",
          body: "Ende-zu-Ende-Verschlüsselung in Chats und Räumen, mit Geräteverifizierung und Wiederherstellungsschlüssel.",
        },
        {
          title: "Anrufe",
          body: "Einzelne Sprach- und Videoanrufe zwischen Telefon und Browser.",
        },
        {
          title: "Für Gespräche gemacht",
          body: "Antworten, Reaktionen, Bearbeiten, Anheften, Weiterleiten, Sprachnachrichten, Sticker und Linkvorschauen.",
        },
        {
          title: "Spaces und Räume",
          body: "Fasse Räume in Spaces zusammen, verwalte Mitglieder und Rechte und durchsuche deinen Verlauf.",
        },
        {
          title: "Deine Sprache",
          body: "Die App spricht 14 Sprachen, mit hellem und dunklem Design und deiner Akzentfarbe.",
        },
        {
          title: "Offen und deins",
          body: "Freie Software unter GPL-3.0. Nutze jeden Matrix-Server, auch deinen eigenen. Kein Lock-in.",
        },
      ],
    },
    platforms: {
      title: "Multiplattformunterstützung",
      available: "Verfügbar",
      planned: "Geplant",
    },
    footer: {
      source: "Quellcode auf GitHub",
      license: "OhMatrix ist freie Software, veröffentlicht unter der GNU GPL v3. Matrix ist ein offener Standard der Matrix.org Foundation.",
    },
  },

  pt: {
    nav: {
      features: "Recursos",
      platforms: "Plataformas",
      source: "GitHub",
      get: "Baixar",
      language: "Idioma",
      theme: "Tema",
    },
    hero: {
      title: "Um belo cliente Matrix",
      intro: "Privado, criptografado, livre e de código aberto",
      get: "Baixar",
      github: "Ver no GitHub",
      web: "Abrir o app web",
    },
    features: {
      title: "Recursos",
      items: [
        {
          title: "Privado por padrão",
          body: "Criptografia de ponta a ponta em conversas e salas, com verificação de dispositivos e chave de recuperação.",
        },
        {
          title: "Chamadas",
          body: "Chamadas de voz e vídeo individuais, entre o celular e o navegador.",
        },
        {
          title: "Feito para conversar",
          body: "Respostas, reações, edições, fixados, encaminhamentos, mensagens de voz, figurinhas e prévias de links.",
        },
        {
          title: "Espaços e salas",
          body: "Agrupe salas em espaços, gerencie membros e permissões e pesquise em todo o histórico.",
        },
        {
          title: "Seu idioma",
          body: "O aplicativo fala 14 idiomas, com temas claro e escuro e a cor de destaque que você escolher.",
        },
        {
          title: "Aberto e seu",
          body: "Software livre sob a GPL-3.0. Use qualquer servidor Matrix, inclusive o seu. Sem aprisionamento.",
        },
      ],
    },
    platforms: {
      title: "Suporte multiplataforma",
      available: "Disponível",
      planned: "Planejado",
    },
    footer: {
      source: "Código-fonte no GitHub",
      license: "OhMatrix é software livre, publicado sob a GNU GPL v3. Matrix é um padrão aberto da Fundação Matrix.org.",
    },
  },

  it: {
    nav: {
      features: "Funzioni",
      platforms: "Piattaforme",
      source: "GitHub",
      get: "Scarica",
      language: "Lingua",
      theme: "Tema",
    },
    hero: {
      title: "Un bel client Matrix",
      intro: "Privato, cifrato, libero e open source",
      get: "Scarica",
      github: "Vedi su GitHub",
      web: "Apri l'app web",
    },
    features: {
      title: "Funzioni",
      items: [
        {
          title: "Privato per impostazione predefinita",
          body: "Cifratura end-to-end in chat e stanze, con verifica dei dispositivi e chiave di recupero.",
        },
        {
          title: "Chiamate",
          body: "Chiamate vocali e video uno a uno, tra telefono e browser.",
        },
        {
          title: "Fatto per conversare",
          body: "Risposte, reazioni, modifiche, messaggi fissati, inoltri, messaggi vocali, sticker e anteprime dei link.",
        },
        {
          title: "Spazi e stanze",
          body: "Raggruppa le stanze in spazi, gestisci membri e permessi e cerca in tutta la cronologia.",
        },
        {
          title: "La tua lingua",
          body: "L'app parla 14 lingue, con temi chiaro e scuro e il colore d'accento che preferisci.",
        },
        {
          title: "Aperto e tuo",
          body: "Software libero sotto GPL-3.0. Usa qualsiasi server Matrix, anche il tuo. Nessun vincolo.",
        },
      ],
    },
    platforms: {
      title: "Supporto multipiattaforma",
      available: "Disponibile",
      planned: "In programma",
    },
    footer: {
      source: "Codice sorgente su GitHub",
      license: "OhMatrix è software libero, pubblicato sotto la GNU GPL v3. Matrix è uno standard aperto della Matrix.org Foundation.",
    },
  },

  ru: {
    nav: {
      features: "Возможности",
      platforms: "Платформы",
      source: "GitHub",
      get: "Скачать",
      language: "Язык",
      theme: "Тема",
    },
    hero: {
      title: "Красивый клиент Matrix",
      intro: "Приватно, зашифровано, свободно и с открытым кодом",
      get: "Скачать",
      github: "Смотреть на GitHub",
      web: "Открыть веб-приложение",
    },
    features: {
      title: "Возможности",
      items: [
        {
          title: "Приватность по умолчанию",
          body: "Сквозное шифрование в личных чатах и комнатах, проверка устройств и ключ восстановления.",
        },
        {
          title: "Звонки",
          body: "Аудио- и видеозвонки один на один между телефоном и браузером.",
        },
        {
          title: "Создано для общения",
          body: "Ответы, реакции, редактирование, закрепление, пересылка, голосовые сообщения, стикеры и предпросмотр ссылок.",
        },
        {
          title: "Пространства и комнаты",
          body: "Объединяйте комнаты в пространства, управляйте участниками и правами, ищите по всей истории.",
        },
        {
          title: "Ваш язык",
          body: "Приложение говорит на 14 языках, со светлой и тёмной темами и вашим акцентным цветом.",
        },
        {
          title: "Открыто и ваше",
          body: "Свободное ПО под GPL-3.0. Любой сервер Matrix, включая ваш собственный. Без привязки.",
        },
      ],
    },
    platforms: {
      title: "Поддержка нескольких платформ",
      available: "Доступно",
      planned: "Запланировано",
    },
    footer: {
      source: "Исходный код на GitHub",
      license: "OhMatrix — свободное ПО, выпущенное под GNU GPL v3. Matrix — открытый стандарт Matrix.org Foundation.",
    },
  },

  ja: {
    nav: {
      features: "機能",
      platforms: "プラットフォーム",
      source: "GitHub",
      get: "アプリを入手",
      language: "言語",
      theme: "テーマ",
    },
    hero: {
      title: "美しい Matrix クライアント",
      intro: "プライベート、暗号化、自由、オープンソース",
      get: "アプリを入手",
      github: "GitHub で見る",
      web: "Web アプリを開く",
    },
    features: {
      title: "機能",
      items: [
        {
          title: "既定でプライベート",
          body: "ダイレクトチャットとルームはエンドツーエンド暗号化。デバイス検証とリカバリーキーに対応。",
        },
        {
          title: "通話",
          body: "スマートフォンとブラウザの間で 1 対 1 の音声・ビデオ通話。",
        },
        {
          title: "会話のために",
          body: "返信、リアクション、編集、ピン留め、転送、ボイスメッセージ、ステッカー、リンクプレビュー。",
        },
        {
          title: "スペースとルーム",
          body: "ルームをスペースにまとめ、メンバーと権限を管理し、履歴全体を検索。",
        },
        {
          title: "あなたの言語",
          body: "14 言語に対応。ライト／ダークテーマとアクセントカラーを選べます。",
        },
        {
          title: "オープンで、あなたのもの",
          body: "GPL-3.0 の自由ソフトウェア。自前を含むどの Matrix サーバーでも使え、囲い込みはありません。",
        },
      ],
    },
    platforms: {
      title: "マルチプラットフォーム対応",
      available: "利用可能",
      planned: "予定",
    },
    footer: {
      source: "GitHub のソースコード",
      license: "OhMatrix は自由ソフトウェアで、GNU GPL v3 の下で公開されています。Matrix は Matrix.org Foundation のオープン標準です。",
    },
  },

  ko: {
    nav: {
      features: "기능",
      platforms: "플랫폼",
      source: "GitHub",
      get: "앱 받기",
      language: "언어",
      theme: "테마",
    },
    hero: {
      title: "아름다운 Matrix 클라이언트",
      intro: "비공개, 암호화, 자유, 오픈 소스",
      get: "앱 받기",
      github: "GitHub에서 보기",
      web: "웹 앱 열기",
    },
    features: {
      title: "기능",
      items: [
        {
          title: "기본이 비공개",
          body: "일대일 채팅과 방에 종단간 암호화를 적용하고, 기기 확인과 복구 키를 지원합니다.",
        },
        {
          title: "통화",
          body: "휴대폰과 브라우저 사이의 1대1 음성·영상 통화.",
        },
        {
          title: "대화를 위해",
          body: "답장, 반응, 편집, 고정, 전달, 음성 메시지, 스티커, 링크 미리보기.",
        },
        {
          title: "스페이스와 방",
          body: "방을 스페이스로 묶고 구성원과 권한을 관리하며 전체 기록을 검색합니다.",
        },
        {
          title: "당신의 언어",
          body: "14개 언어를 지원하며, 밝은/어두운 테마와 원하는 강조 색을 고를 수 있습니다.",
        },
        {
          title: "열려 있고 당신의 것",
          body: "GPL-3.0 자유 소프트웨어. 직접 운영하는 서버를 포함해 어떤 Matrix 서버든 사용하세요. 종속되지 않습니다.",
        },
      ],
    },
    platforms: {
      title: "멀티 플랫폼 지원",
      available: "사용 가능",
      planned: "예정",
    },
    footer: {
      source: "GitHub의 소스 코드",
      license: "OhMatrix는 자유 소프트웨어이며 GNU GPL v3로 배포됩니다. Matrix는 Matrix.org 재단의 열린 표준입니다.",
    },
  },

  hi: {
    nav: {
      features: "विशेषताएँ",
      platforms: "प्लेटफ़ॉर्म",
      source: "GitHub",
      get: "ऐप पाएँ",
      language: "भाषा",
      theme: "थीम",
    },
    hero: {
      title: "एक सुंदर Matrix क्लाइंट",
      intro: "निजी, एन्क्रिप्टेड, स्वतंत्र, ओपन-सोर्स",
      get: "ऐप पाएँ",
      github: "GitHub पर देखें",
      web: "वेब ऐप खोलें",
    },
    features: {
      title: "विशेषताएँ",
      items: [
        {
          title: "डिफ़ॉल्ट रूप से निजी",
          body: "सीधी चैट और रूम में एंड-टू-एंड एन्क्रिप्शन, डिवाइस सत्यापन और रिकवरी कुंजी के साथ।",
        },
        {
          title: "कॉल",
          body: "फ़ोन और ब्राउज़र के बीच एक-से-एक आवाज़ और वीडियो कॉल।",
        },
        {
          title: "बातचीत के लिए बना",
          body: "जवाब, प्रतिक्रियाएँ, संपादन, पिन, फ़ॉरवर्ड, आवाज़ संदेश, स्टिकर और लिंक प्रीव्यू।",
        },
        {
          title: "स्पेस और रूम",
          body: "रूम को स्पेस में समूहित करें, सदस्यों और अनुमतियों को संभालें, और पूरे इतिहास में खोजें।",
        },
        {
          title: "आपकी भाषा",
          body: "ऐप 14 भाषाएँ बोलता है, हल्की और गहरी थीम तथा अपनी पसंद के एक्सेंट रंग के साथ।",
        },
        {
          title: "खुला और आपका",
          body: "GPL-3.0 के अंतर्गत मुक्त सॉफ़्टवेयर। अपने सहित कोई भी Matrix सर्वर इस्तेमाल करें। कोई बंधन नहीं।",
        },
      ],
    },
    platforms: {
      title: "मल्टी प्लेटफ़ॉर्म समर्थन",
      available: "उपलब्ध",
      planned: "नियोजित",
    },
    footer: {
      source: "GitHub पर स्रोत कोड",
      license: "OhMatrix मुक्त सॉफ़्टवेयर है, GNU GPL v3 के अंतर्गत जारी। Matrix, Matrix.org फ़ाउंडेशन का खुला मानक है।",
    },
  },

  bn: {
    nav: {
      features: "বৈশিষ্ট্য",
      platforms: "প্ল্যাটফর্ম",
      source: "GitHub",
      get: "অ্যাপ নিন",
      language: "ভাষা",
      theme: "থিম",
    },
    hero: {
      title: "একটি সুন্দর Matrix ক্লায়েন্ট",
      intro: "ব্যক্তিগত, এনক্রিপ্টেড, মুক্ত, ওপেন-সোর্স",
      get: "অ্যাপ নিন",
      github: "GitHub-এ দেখুন",
      web: "ওয়েব অ্যাপ খুলুন",
    },
    features: {
      title: "বৈশিষ্ট্য",
      items: [
        {
          title: "ডিফল্টভাবে ব্যক্তিগত",
          body: "সরাসরি চ্যাট ও রুমে এন্ড-টু-এন্ড এনক্রিপশন, ডিভাইস যাচাই ও রিকভারি কী সহ।",
        },
        {
          title: "কল",
          body: "ফোন ও ব্রাউজারের মধ্যে এক-একটি ভয়েস ও ভিডিও কল।",
        },
        {
          title: "কথাবার্তার জন্য তৈরি",
          body: "উত্তর, প্রতিক্রিয়া, সম্পাদনা, পিন, ফরোয়ার্ড, ভয়েস বার্তা, স্টিকার ও লিংক প্রিভিউ।",
        },
        {
          title: "স্পেস ও রুম",
          body: "রুমগুলো স্পেসে গুছিয়ে রাখুন, সদস্য ও অনুমতি পরিচালনা করুন, এবং পুরো ইতিহাসে খুঁজুন।",
        },
        {
          title: "আপনার ভাষা",
          body: "অ্যাপটি ১৪টি ভাষায় কথা বলে, হালকা ও গাঢ় থিম এবং আপনার পছন্দের অ্যাকসেন্ট রঙ সহ।",
        },
        {
          title: "খোলা এবং আপনার",
          body: "GPL-3.0-এর অধীনে মুক্ত সফটওয়্যার। নিজের সহ যেকোনো Matrix সার্ভার ব্যবহার করুন। কোনো বাঁধন নেই।",
        },
      ],
    },
    platforms: {
      title: "মাল্টি প্ল্যাটফর্ম সমর্থন",
      available: "উপলব্ধ",
      planned: "পরিকল্পিত",
    },
    footer: {
      source: "GitHub-এ সোর্স কোড",
      license: "OhMatrix মুক্ত সফটওয়্যার, GNU GPL v3-এর অধীনে প্রকাশিত। Matrix হলো Matrix.org ফাউন্ডেশনের একটি খোলা মান।",
    },
  },

  id: {
    nav: {
      features: "Fitur",
      platforms: "Platform",
      source: "GitHub",
      get: "Unduh",
      language: "Bahasa",
      theme: "Tema",
    },
    hero: {
      title: "Klien Matrix yang indah",
      intro: "Privat, terenkripsi, bebas, dan sumber terbuka",
      get: "Unduh",
      github: "Lihat di GitHub",
      web: "Buka aplikasi web",
    },
    features: {
      title: "Fitur",
      items: [
        {
          title: "Privat secara bawaan",
          body: "Enkripsi ujung ke ujung di obrolan dan ruang, dengan verifikasi perangkat dan kunci pemulihan.",
        },
        {
          title: "Panggilan",
          body: "Panggilan suara dan video satu lawan satu, antara ponsel dan browser.",
        },
        {
          title: "Dibuat untuk percakapan",
          body: "Balasan, reaksi, sunting, sematkan, teruskan, pesan suara, stiker, dan pratinjau tautan.",
        },
        {
          title: "Ruang dan space",
          body: "Kelompokkan ruang ke dalam space, kelola anggota dan izin, dan cari di seluruh riwayat.",
        },
        {
          title: "Bahasa Anda",
          body: "Aplikasi ini berbicara 14 bahasa, dengan tema terang dan gelap serta warna aksen pilihan Anda.",
        },
        {
          title: "Terbuka dan milik Anda",
          body: "Perangkat lunak bebas di bawah GPL-3.0. Gunakan server Matrix apa pun, termasuk milik Anda sendiri. Tanpa penguncian.",
        },
      ],
    },
    platforms: {
      title: "Dukungan multiplatform",
      available: "Tersedia",
      planned: "Direncanakan",
    },
    footer: {
      source: "Kode sumber di GitHub",
      license: "OhMatrix adalah perangkat lunak bebas, dirilis di bawah GNU GPL v3. Matrix adalah standar terbuka dari Matrix.org Foundation.",
    },
  },
};
