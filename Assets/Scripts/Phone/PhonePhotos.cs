using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;

namespace TidalResonance.Phone
{
    public sealed class PhonePhotos : MonoBehaviour
    {
        [Serializable]
        public sealed class Picture
        {
            public RawImage image;
            public Text fallback;
            public Button button;

            public void Clear()
            {
                if (image.texture) Destroy(image.texture);
                image.texture = null;
                image.enabled = false;
                fallback.enabled = false;
            }
        }

        [Header("Phone")]
        public Button cameraApp, albumApp;
        public Image shell;
        public GameObject mask;
        public RectTransform photoPages;

        [Header("Viewfinder")]
        public GameObject viewfinder;
        public Button shutter, cameraBack;
        public Text status;
        public Image flash;
        public Picture latest;

        [Header("Album and preview")]
        public GameObject gallery, grid, empty, detail;
        public Button albumBack, openCamera, previous, next;
        public Text title, counter;
        public Picture[] slots;
        public Picture preview;

        private PhoneManager phone;
        private string folder;
        private readonly List<Renderer> hidden = new List<Renderer>();
        private string[] files = Array.Empty<string>();
        private PhoneCapture capture;
        private int PageSize => slots.Length;
        // The height field caches moving silhouettes independently of normal rendering.
        private static void RefreshLighting()
        {
            var camera = Camera.main;
            if (camera && camera.TryGetComponent(out VFX.HeightLightCamera lighting))
                lighting.RefreshScene();
        }
        private bool fromCamera, shooting, shellEnabled;
        private int selected, page;

        internal void Initialize(PhoneManager manager)
        {
            phone = manager;
            shellEnabled = shell.enabled;
            folder = Path.Combine(Application.persistentDataPath, "Photos", phone.owner.CharacterId);
            Bind(cameraApp, () => phone.OpenPhotos(false));
            Bind(albumApp, () => phone.OpenPhotos(true));
            Bind(cameraBack, phone.Back);
            Bind(albumBack, phone.Back);
            Bind(shutter, Shoot);
            Bind(latest.button, Album);
            Bind(openCamera, () => { fromCamera = true; Viewfinder(); });
            Bind(previous, () => Move(-1));
            Bind(next, () => Move(1));
            for (int i = 0; i < slots.Length; i++)
            {
                int slot = i;
                Bind(slots[i].button, () => Detail(page * PageSize + slot));
            }
            photoPages.gameObject.SetActive(false);
        }

        private void Bind(Button button, UnityAction action)
        {
            button.onClick.AddListener(() =>
            {
                if (!Dialog.IsOpen && !phone.IsTransitioning) action();
            });
        }

        private void LateUpdate()
        {
            if (photoPages.gameObject.activeSelf)
                photoPages.sizeDelta = ((RectTransform)transform.parent).rect.size;
        }

        private void Clear()
        {
            StopAllCoroutines();
            capture?.Dispose();
            capture = null;
            foreach (var renderer in hidden) if (renderer) renderer.forceRenderingOff = false;
            if (hidden.Count > 0) RefreshLighting();
            hidden.Clear();
            latest.Clear();
            preview.Clear();
            foreach (var slot in slots) slot.Clear();
            flash.gameObject.SetActive(false);
        }

        internal void Hide()
        {
            Clear();
            photoPages.gameObject.SetActive(false);
            shell.enabled = shellEnabled;
            mask.SetActive(true);
        }

        internal void Show(bool album)
        {
            shell.enabled = false;
            mask.SetActive(false);
            photoPages.gameObject.SetActive(true);
            page = 0;
            fromCamera = !album;
            Refresh();
            if (album) Album();
            else Viewfinder();
        }

        private void Refresh()
        {
            try
            {
                files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.png") : Array.Empty<string>();
                Array.Sort(files, (a,b) => string.CompareOrdinal(b,a));
            }
            catch (Exception ex) { Debug.LogWarning(ex.Message); files = Array.Empty<string>(); }
        }

        internal bool StepBack()
        {
            if (shooting) return false;
            if (selected >= 0) Album();
            else if (fromCamera) Viewfinder();
            else return false;
            return true;
        }

        private void BeginPage(bool camera)
        {
            Clear();
            selected = -1;
            shooting = camera;
            viewfinder.SetActive(camera);
            gallery.SetActive(!camera);
        }

        private void Viewfinder()
        {
            BeginPage(true);
            if (phone.Player)
                foreach (var renderer in phone.Player.GetComponentsInChildren<Renderer>(true))
                {
                    if (renderer.forceRenderingOff) continue;
                    hidden.Add(renderer);
                    renderer.forceRenderingOff = true;
                }
            RefreshLighting();
            UpdateThumbnail();
            if (status) status.text = $"相机    /    {files.Length:000}";
        }

        private void UpdateThumbnail()
        {
            latest.Clear();
            if (files.Length > 0) Photo(latest, 0, true);
            else
            {
                latest.fallback.text = "相册";
                latest.fallback.enabled = true;
            }
        }

        private void Shoot()
        {
            if (capture != null || !Camera.main) return;
            capture = new PhoneCapture(Camera.main);
            StartCoroutine(Expose());
        }

        private IEnumerator Expose()
        {
            float timeout = Time.realtimeSinceStartup + 3;
            while (!capture.Ready && Time.realtimeSinceStartup < timeout) yield return null;
            try
            {
                if (!capture.Ready) throw new TimeoutException("Camera did not render.");
                capture.Save(folder);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("照片保存失败 " + ex.Message);
                if (status) status.text = "照片保存失败";
                yield break;
            }
            finally { capture.Dispose(); capture = null; }
            Refresh();
            page = 0;
            UpdateThumbnail();
            if (status) status.text = $"已保存    /    {files.Length:000}";
            flash.gameObject.SetActive(true);
            flash.canvasRenderer.SetAlpha(1);
            flash.CrossFadeAlpha(0, .18f, true);
        }

        private void Album()
        {
            BeginPage(false);
            title.text = $"小禾的相册    /    {files.Length:000}";
            empty.SetActive(files.Length == 0);
            detail.SetActive(false);
            grid.SetActive(files.Length > 0);
            for (int i = 0; i < PageSize; i++)
            {
                int index = page * PageSize + i;
                slots[i].button.gameObject.SetActive(index < files.Length);
                if (index < files.Length) Photo(slots[i], index, true);
            }
            Navigation(page, (files.Length + PageSize - 1) / PageSize);
        }

        private void Detail(int index)
        {
            BeginPage(false);
            selected = index;
            page = index / PageSize;
            grid.SetActive(false);
            empty.SetActive(false);
            detail.SetActive(true);
            Photo(preview, index, false);
            title.text = File.GetLastWriteTime(files[index]).ToString("yyyy.MM.dd    HH:mm:ss");
            Navigation(index, files.Length);
        }

        private void Move(int delta)
        {
            if (selected >= 0) Detail(selected + delta);
            else
            {
                page += delta;
                Album();
            }
        }

        private void Navigation(int index, int count)
        {
            previous.gameObject.SetActive(index > 0);
            next.gameObject.SetActive(index + 1 < count);
            counter.gameObject.SetActive(count > 0);
            counter.text = $"{index+1}    /    {count}";
        }

        private void Photo(Picture picture, int index, bool small)
        {
            var tex = new Texture2D(2,2,TextureFormat.RGB24,false);
            try
            {
                if (!tex.LoadImage(File.ReadAllBytes(files[index]),true)) throw new IOException("Invalid PNG");
                float ratio = (float)tex.width/tex.height;
                if (small && tex.width > 512)
                {
                    int h = Mathf.Max(1,Mathf.RoundToInt(512/ratio));
                    var temp = RenderTexture.GetTemporary(512,h,0);
                    var old = RenderTexture.active;
                    try
                    {
                        Graphics.Blit(tex,temp);
                        RenderTexture.active = temp;
                        Destroy(tex);
                        tex = new Texture2D(512,h,TextureFormat.RGB24,false);
                        tex.ReadPixels(new Rect(0,0,512,h),0,0);
                        tex.Apply(false,true);
                    }
                    finally { RenderTexture.active=old; RenderTexture.ReleaseTemporary(temp); }
                }
                picture.image.texture = tex;
                picture.image.enabled = true;
                picture.image.GetComponent<AspectRatioFitter>().aspectRatio = ratio;
            }
            catch (Exception ex)
            {
                Destroy(tex);
                Debug.LogWarning(ex.Message);
                picture.fallback.text = "无法读取";
                picture.fallback.enabled = true;
            }
        }
    }
}
