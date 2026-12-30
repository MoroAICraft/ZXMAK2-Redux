using System;
using ZXMAK2.Dependency;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Entities;


namespace ZXMAK2.Host.Services
{
    public class UserQueryProxy : IUserQuery, IActionUserQuery, IUserOperation
    {
        private readonly IResolver m_resolver;

        public void Run(string caption, Action<Action<string>> operation)
        {
            var progress = GetService() as IUserOperation;
            if (progress != null) progress.Run(caption, operation);
            else operation(message => { });
        }
        
        public UserQueryProxy(IResolver resolver)
        {
            m_resolver = resolver;
        }


        public DlgResult Show(
            string message, 
            string caption, 
            DlgButtonSet buttonSet, 
            DlgIcon icon)
        {
            var service = GetService();
            if (service == null)
            {
                return DlgResult.Cancel;
            }
            return service.Show(message, caption, buttonSet, icon);
        }

        public DlgResult ShowActions(string message, string caption,
            string acceptText, string discardText, string cancelText)
        {
            var service = GetService();
            var actions = service as IActionUserQuery;
            if (actions != null)
                return actions.ShowActions(message, caption, acceptText, discardText, cancelText);
            return service == null ? DlgResult.Cancel : service.Show(message + "\n\nYes: " +
                acceptText + "\nNo: " + discardText + "\nCancel: " + cancelText,
                caption, DlgButtonSet.YesNoCancel, DlgIcon.Question);
        }

        public bool QueryText(
            string caption, 
            string text, 
            ref string value)
        {
            var service = GetService();
            if (service == null)
            {
                return false;
            }
            return service.QueryText(caption, text, ref value);
        }

        public bool QueryValue(
            string caption, 
            string text, 
            string format, 
            ref int value, 
            int min, 
            int max)
        {
            var service = GetService();
            if (service == null)
            {
                return false;
            }
            return service.QueryValue(caption, text, format, ref value, min, max);
        }

        public object ObjectSelector(object[] objArray, string caption)
        {
            var service = GetService();
            if (service == null)
            {
                return null;
            }
            return service.ObjectSelector(objArray, caption);
        }

        private IUserQuery GetService()
        {
            var viewResolver = m_resolver.TryResolve<IResolver>("View");
            if (viewResolver == null)
            {
                return null;
            }
            var service = viewResolver.TryResolve<IUserQuery>();
            if (service != null && service.GetType() == GetType())
            {
                Logger.Error("UserQueryProxy: circular dependency detected");
                return null;
            }
            return service;
        }
    }
}
