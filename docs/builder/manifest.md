# Customizing Your Web App Manifest

Many capabilities of Progressive Web Apps are exposed through your app's manifest, and you can use the PWABuilder service to edit your manifest and enhance your app.

To edit your manifest via the PWABuilder site:

1. Get to your app's report card page. If you need guidance on this, visit the [Quick Start.](/builder/quick-start)

2. In the `Manifest` subsection, click `Edit Your Manifest`.

3. A modal with several tabs will open. Each tab will contain different settings for editing your manifest, along with brief tooltips on what each member means.

4. Once you've edited your manifest to your liking, you can either download your manifest with the `Download Manifest` button at the bottom of the modal, or copy-paste it from the `Code` tab on the far right.

If you want more in depth documentation on manifest members, full descriptions for each member follow below. They are separated into the sections they appear in on the PWABuilder website.

## Manifest detection API

Find a website's manifest with:

```http
GET https://www.pwabuilder.com/api/manifests/find?site=https%3A%2F%2Fexample.com
```

`site` must be a URL-encoded, absolute HTTPS URL pointing to a public address, without credentials. PWABuilder first inspects the HTML and then tries browser-based discovery if needed.

On success, HTTP `200` returns:

```json
{
  "manifestUrl": "https://example.com/manifest.json",
  "manifest": {
    "name": "Example app",
    "start_url": "/"
  }
}
```

`manifest` is the original JSON object, not a JSON string or a sanitized analysis result. Custom properties and inline base64 images are preserved. `manifestUrl` is the original absolute URL, including a data URL when applicable. JSON whitespace and escaping may differ from the source.

The original manifest and the complete serialized response must each fit within **2 MB (2,097,152 UTF-8 bytes)**. The response limit includes the manifest URL, JSON envelope, and escaping; exactly 2,097,152 bytes is allowed. Website HTML fetching is also limited to 2 MB.

Failures return `application/problem+json` with `status`, `title`, and `detail`: `400` for invalid or non-public URLs, `404` when no manifest is found, `413` when the manifest or result is too large, `502` for upstream fetch, browser, or manifest JSON errors, and `500` for unexpected server errors. A manifest must have a JSON object root.

The legacy `/api/manifests/findManifestLegacyApiV2` endpoint is unchanged and still returns its legacy response format.

## Info

### name: `string`

`name` is a required member that specifies the display name for your application. Anywhere where a name for this application would be displayed, this value will be used. 

This name should usually align with the store listings associate with your applications.

The name of your application also must be at least two characters in length.

```json
"name": "WebBoard: A Drawing App"
```

### short_name: `string`

`short_name` functions similarly as the `name` member, except that it will only be used when there is not enough character space to display the applications regular name. 

It is recommended that `short_name` be 12 characters or less in length.

```json
"short_name": "WebBoard"
```

?> `short_name` isn't required by Web Standards, but is a required member for packaging with the PWABuilder service. `short_name` must be 3 or more characters to ensure you can package for all stores.

### id: `string`

`id` is an optional member that functions as a unique identifier for your Progressive Web App that is separate from members that may change over time (such as `name` or `start_url`). `id` allows the browser to properly associate your app's identity with a specific install, regardless of whether or not the value of other manifest members changes.

```json
{
  id: "/?homescreen=1"
}
```

### description: `string`

`description` is an optional member that can be used to describe the functionality and purpose of your app.

Just like `short_name`, this data should usually align with any store listings.

```json
"description": "WebBoard is your go to application for quick doodles, notes, or sketches!"
```

### background_color: `string`

`background_color` is an optional member that represents the page color of the window that your application will be opened in. This is the color that your app will default to before any styles are loaded. Once styles are loaded, your application will use the background color defined in your CSS.

```json
"background_color": "green"
```

!> PWABuilder expects a HEX color value for this member. [Convert an RGB color value to HEX](https://www.rgbtohex.net/).

### theme_color: `string`

`theme_color` is an optional member that changes the default color used by certain OS features. For example, this would change the color of your title bar when the application is installed on Windows.

```json
"theme_color": "purple"
```

!> PWABuilder expects a HEX color value for this member. [Convert an RGB color value to HEX](https://www.rgbtohex.net/).

## Settings

### start_url: `string`

`start_url` is a required member that specifies that URL that will be launched when a user opens your application. This URL can either be an absolute or relative path.

```json
"start_url": "https://docs.pwabuilder.com"
```

### dir: `string`

`dir` is an optional member that specifies the text direction for your PWA. 

It has three values to choose from:

* `auto` - No set directionality for your app.
* `ltr` - Text will go from left to right.
* `rtl` - Text will go from right to left.

```json
"dir": "ltr"
```

### scope: `string`

`scope` is an optional member that defines which URL are within the navigation scope of your application. If the user navigates outside of your app's scope, the will be navigated to a normal browser window.

`scope` can often just be set to the base URL of your PWA.

```json
"scope": "https://docs.pwabuilder.com"
```

### lang: `string`
`lang` is an optional member that specifies the primary language of your app. The `Language` member expects a proper subtag for each language. [View the IANA language subtag registry](https://www.iana.org/assignments/language-subtag-registry/language-subtag-registry).


```json
"lang": "en"
```

### orientation: `string`

`orientation` is an optional member that specifies the default display orientation for your application. It can be any of the following values:

* `any`
* `natural`
* `portrait`
* `landscape`
* `portrait-primary`
* `portrait-secondary`
* `landscape-primary`
* `landscape-secondary`

```json
"orientation": "portrait"
```


### display: `string`

`display` is an optional member that specifies the display mode that the website should default to.

`display` can take any of the following values:

* `browser`: The applications will open in a standard browser window.
* `minimal-ui`: The application will open in a minimal browser window that still includes certain UI features, such as navigation.
* `standalone`: The application will open in its own window with no browser UI elements.
* `fullscreen`: The application will make use of all available display space.

`display` will default to `browser` if not specified.

```json
"display": "standalone"
```

### display_override: `Array`

`display_override` is similar to the `display` member, but allows you to select a fallback order for different display modes.

In addition to the four display values above, `display_override` can also take the value `window-controls-overlay`. `window-controls-overlay` is a desktop-only display mode and adds a native-style overlay to the top of your application. 

```json
"display_override": [
  "window-controls-overlay",
  "standalone",
  "browser"
]
```

!> You can learn more about how to implement `window-controls-overlay` in the [Adding App Capabilities](/home/native-features?id=window-controls-overlay) documentation.

## Platform

### iarc_rating_id: `string`

`iarc_rating_id` is an optional member that allows you to specify a suitable age range for their application. A rating ID is obtained by answering a questionnaire about an application, and then providing the associated ID for that application.


[Read more about how IARC works](https://www.globalratings.com/how-iarc-works/).


```json
"iarc_rating_id": "e58c174a-81d2-5c3c-32cc-34b8de4a52e9"
```

### related_applications: `Array`

`related_applications` is an optional member that specifies applications that have similar or adjacent functionality to your application. This member allows users and store listings to complement your application with related technology.

This member is an array of application objects, each of which contains a `platform` (the platform that the application is available on), `url` (the web URL where the app can be found), and `id` (the unique ID that specifies the application on the given platform) value. 

```json
"related_applications": [
  {
    "platform": "windows",
    "url": "https://www.example-app.com",
    "id": "example.ExampleApp"
  },
  {
    "platform": "play",
    "url": "https://www.example-app-2.com"
  }
]
```

### prefer_related_applications: `boolean`

`prefer_related_applications` is an optional member that specifies whether or not `related_applications` should be preferred to this one. This member defaults to `false`, but if set to true, the browser may recommend an alternate application to the user.

```json
"prefer_related_applications": true
```

### shortcuts: `Array`

`shortcuts` is an optional member that specifies a list of key tasks within your application. These shortcuts can be displayed by the operating system to allow a user to launch directly to a specific part of the application.

The `shortcuts` member is an array of `shortcut` objects, which can contain the following members:

*  `name`: The display name of the shortcut. ***Required member*** 
*  `url`: The url that the shortcut will open to. ***Required member***
* `short_name`: The shortened display name for when display space is limited.
* `description`: A string description of the shortcut.
* `icons`: A set of icons used to represent the shortcut. This array must include a 96x96 icon.

```json
"shortcuts": [
  {
    "name": "About",
    "url": "/about"
  },
  {
    "name": "Send Message",
    "url": "/new-message",
    "description": "Open a chat with another user and send a message to them."
  }
]
```

!> You can learn more about Shortcuts in the [Adding App Capabilities](/home/-features?id=shortcuts) documentation.

### protocol_handlers: `Array`

`protocol_handlers` is an optional member that specifies an array of protocols that the application can handle. A protocol handler will contain `protocol` and `url` members to specify how each valid protocol is handled.

```json
"protocol_handlers": [
  {
    "protocol": "web+music",
    "url": "/play?track=%s"
  }
]
```

?> The `%s` token will be replaced with the URL starting with that protocol handler.

### categories: `Array`

`categories` is an optional member that specifies an array of categories that the application belongs to. Though this array isn't limited to specific values, you can [view the list of known manifest categories](https://github.com/w3c/manifest/wiki/Categories).

```json
"categories": ["games", "finance", "navigation"]
```

### edge_side_panel: `Object`

`edge_side_panel` is an optional member that specifies whether or not your app supports the side panel view in Microsoft Edge. The side panel provides an alternative view that allows your app to display UI in a manner conducive to side-by-side browsing. [Learn more about Microsoft Edge side panel use cases](https://learn.microsoft.com/microsoft-edge/progressive-web-apps-chromium/how-to/sidebar#enable-sidebar-support-in-your-pwa).
You can also specify the `preferred_width` member as part of your `edge_side_panel` specification.

```json
{
  "edge_side_panel": {
    "preferred_width": 400
  }
}
```

## Icons

### icons: `Array`
`icons` is a required member that specifies an array of icons to be used by your application for varying contexts and situations, such as in the action bar of your preferred operating system.
#### PWABuilder Icon Validations

The PWABuilder service enforces several validations to keep the icons for your app optimal:

* Your icons array must have at least one icon with purpose set to `any`.

* Your icons array must have at least one icon with a size of at least `512x512`.

* If your icons array includes a `maskable` icon, this must be included as a **separate** icon, and can't be added as a dual icon type (like `any maskable`, for example). This is because using `maskable` icons as `any` can result in icons not being displayed optimally.

These validations are implemented so that your progressive web app will always have an icon that looks appropriate, regardless of the operating system or context they are viewed in.

```json
"icons": [
  {
      "src": "https://www.pwabuilder.com/assets/icons/icon_192.png",
      "sizes": "192x192",
      "type": "image/png",
      "purpose": "any"
  },
  {
      "src": "https://www.pwabuilder.com/assets/icons/icon_512.png",
      "sizes": "512x512",
      "type": "image/png",
      "purpose": "maskable"
  }
]
```

If you only want to provide a single icon, your icons array could also look like this:

```json
"icons": [
  {
      "src": "https://www.pwabuilder.com/assets/icons/icon_512.png",
      "sizes": "512x512",
      "type": "image/png",
      "purpose": "any"
  }
]
```

?> You can use [PWABuilder](https://www.pwabuilder.com/) to help you generate icons.

## Screenshots

### screenshots: `Array`

`screenshots` is an optional member that specifies an array of screenshots that can showcase your application in app stores.

Setting screenshots is a great way to provide context about your application before users choose to download it.

```json
"screenshots" : [
  {
    "src": "screenshot.jpg",
    "sizes": "1280x720",
    "type": "image/jpg",
    "platform": "wide",
  }
]
```

?> You can use [PWABuilder](https://www.pwabuilder.com/) to help you generate screenshots.

## Share

### share_target: `Object`

`share_target` is an optional member that allows your progressive web app to be registered as a share target. Share targets can be shared to from the native operating system's share dialog.

The `share_target` member is an object which can contain the following members:

*  `action`: The URL within the scope of your app that your app will handle the share action. ***Required member*** 
*  `method`: `GET` or `POST`. Use `POST` if the shared data includes binary data like images.
* `enctype`: The encoding of the data when the method is a `POST` request. Otherwise, ignored.
* `params`: The object that allows you to configure the share parameters. Should corresponded to the object exposed by `navigator.share()`. ***Required member*** 
    * `title`: Name of the query parameter for the title of the document being shared.
    * `text`: Name of the query parameter for the body of the message being shared.
    * `url`: Name of the query parameter for the URL being shared.
    * `files`
        * `name`: Name of the form field used to share files.
        * `accept`: A string or array of strings of accepted MIME types or extensions.

```json
"share_target": {
  "action": "/handle-shared-content/",
  "method": "GET",
  "params": {
    "title": "title",
    "url": "url"
  }
}

"share_target": {
    "action": "/collect-files",
    "method": "POST",
    "enctype": "multipart/form-data",
    "params": {
      "title": "title",
      "text": "text",
      "url": "url",
      "files": [
        {
          "name": "lists",
          "accept": ["text/csv", ".csv"]
        }
      ]
    }
  }
```

!> You can learn more about using the Web Share API in the [Adding App Capabilities](/home/native-features?id=web-share-api) documentation.

## Handlers

### file_handlers: `Array`

`file_handlers` is an optional member that specifies how your progressive web app should handle different file types.

The `file_handlers` member is an array of `file_handler` objects, which can contain the following members:

* `action`: The URL within the scope of your app that your app will open to when handling the given file type. ***Required member*** 
* `accept`: An object that contains the MIME-types that the above url can handle as keys and file extensions as values. ***Required member*** 
* `icons`: A list of `icon` objects that will show when given the option to open the given file with your app.
* `launch_type`: Dictates if multiple app instances can launch when handling several files at once. This member defaults to `single-client` but can also be set to `multiple-clients` if you want an app instance to launch for each file being handled.

```json
"file_handlers": [
    {
      "action": "/open-pdf",
      "accept": {
        "application/pdf": [".pdf"]
      },
      "icons": [
        {
          "src": "pdf-icon.png",
          "sizes": "256x256",
          "type": "image/png"
        }
      ],
      "launch_type": "single-client"
    },
    {
      "action": "/show-model",
      "accept": {
        "application/sla": ".stl",
        "application/octet-stream": ".fbx"
      },
      "icons": [
        {
          "src": "3d-printer-icon.png",
          "sizes": "256x256",
          "type": "image/png"
        }
      ],
      "launch_type": "multiple-clients"
    }

]
```

### launch_handler: `object`

`launch_handler` is an optional member that specifies whether your app should be a single-instance app. For example,

```json
"launch_handler": {
    "client_mode": "focus-existing"
}
```

`client_mode` must be one of the following:

* `auto`:  The behaviour is up to the user agent to decide what works best for the platform. This reflects the status quo of user agent implementations prior to this proposal: mobile agents typically navigate an existing client, while desktop agents typically create a new one and avoid clobbering state.
* `navigate-new`: A new browsing context is created in a web app window to load the launch's target URL.
* `navigate-existing`: The most recently interacted with browsing context in a web app window is navigated to the launch's target URL.
* `focus-existing`: The most recently interacted with browsing context in a web app window is chosen to handle the launch. A new LaunchParams with its targetURL set to the launch URL will be enqueued in the document's window.launchQueue.

`client_mode` can alternately be set to a list of values, with the first valid value being used. This enables backwards compatibility should new values be introduced in the future. For example,

```json
"launch_handler": {
    "client_mode": ["some-new-future-value", "focus-existing", "auto"] 
}
```

### scope_extensions: `Array`

`scope_extensions` is an optional member that specifies a list of origin patterns to associate with. This allows for your app to control multiple subdomains and top-level domains as a single entity.

```json
"scope_extensions": [
    {"origin": "*.pwabuilder.com"},
    {"origin": "docs.pwabuilder.co.uk"},
    {"origin": "*.pwabuilder.co.uk"},
  ]
```

In order to allow for your app to intercept links, you must specify `web-app-origin-association` that must be located at `https://<associated origin>/.well-known/web-app-origin-association`.

```json
{
  "web_apps": [
    {
      "web_app_identity": "https://docs.pwabuilder.com/"
    }
  ]
}
```

?> The combination of `launch_handler` and `scope_extensions` is intended to be a replacement for the `url_handlers` member.
