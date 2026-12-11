using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ReplyMate;
public sealed class NewCategoryDialog : AppDialog
{
    public Category? Result { get; private set; }
    public NewCategoryDialog(IReadOnlyList<Category> categories)
    {
        Title="新建分类"; Width=430; Height=330; MinWidth=360; MinHeight=300; WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new StackPanel { Margin=new Thickness(18) }; Content=panel;
        var name=new TextBox(); panel.Children.Add(Ui.Label("分类名称")); panel.Children.Add(name);
        var roots=new List<Category> { new() { Id="none",Name="无（一级分类）" } }; roots.AddRange(categories.Where(c=>c.ParentId==null));
        var parent=new ComboBox { ItemsSource=roots,DisplayMemberPath="Name",SelectedValuePath="Id",SelectedValue="none" };
        panel.Children.Add(Ui.Label("上级分类（最多两级）")); panel.Children.Add(parent);
        var status=new TextBlock { TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,8,4,8) }; panel.Children.Add(status);
        var actions=new WrapPanel { HorizontalAlignment=HorizontalAlignment.Right }; panel.Children.Add(actions);
        actions.Children.Add(Ui.Button("取消",()=>DialogResult=false));
        actions.Children.Add(Ui.Button("使用此分类",()=> {
            var value=name.Text.Trim(); var parentId=parent.SelectedValue as string;
            if(parentId=="none") parentId=null;
            if(value.Length==0) { status.Text="请填写分类名称。"; return; }
            if(categories.Any(c=>c.ParentId==parentId && c.Name.Equals(value,StringComparison.OrdinalIgnoreCase))) { status.Text="同一层级已存在这个名称，请从分类列表选择。"; return; }
            Result=new Category { Name=value,ParentId=parentId }; DialogResult=true;
        },true));
    }
}
